using Gameoteca.Services;
using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Gameoteca.Views
{
    public partial class CoverSearchWindow : Window
    {
        // Lista ligada ao ListBox. ObservableCollection avisa a tela sozinha quando adicionamos/limpamos itens.
        private readonly ObservableCollection<CoverCandidate> _results = new();

        // Cancelamento em dois níveis:
        //  - _lifetimeCts: vale enquanto a janela estiver aberta (cancelado ao fechar, para não deixar
        //    downloads rodando "no vazio" depois que o usuário saiu).
        //  - _searchCts: um por busca; se o usuário buscar de novo, a busca anterior é cancelada.
        private readonly CancellationTokenSource _lifetimeCts = new();
        private CancellationTokenSource? _searchCts;

        /// <summary>A capa escolhida (lida pelo DialogService depois que a janela fecha com OK).</summary>
        public CoverCandidate? SelectedCover { get; private set; }

        public CoverSearchWindow(string gameTitle)
        {
            InitializeComponent();

            // Já começa com o nome "limpo" (sem "(USA)", "[!]"...); o usuário pode editar antes de buscar.
            TxtQuery.Text = CoverSearchService.CleanTitle(gameTitle);
            TxtApiKey.Text = ApiKeyStore.SteamGridDbKey ?? "";
            LstCovers.ItemsSource = _results;

            // Busca automática assim que a janela aparece: o caso comum é "só quero ver as capas deste jogo".
            Loaded += async (_, _) => await RunSearchAsync();
            Closed += (_, _) =>
            {
                _searchCts?.Cancel();
                _lifetimeCts.Cancel();
            };
        }

        // -------------------- Busca --------------------

        private async Task RunSearchAsync()
        {
            var query = TxtQuery.Text.Trim();
            if (query.Length == 0)
            {
                LblStatus.Text = "Digite o nome do jogo para buscar.";
                return;
            }

            // Cancela a busca anterior (se houver) e começa uma nova ligada ao ciclo de vida da janela.
            _searchCts?.Cancel();
            var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
            _searchCts = cts;

            _results.Clear();
            BtnUse.IsEnabled = false;
            LblStatus.Text = "Buscando capas...";
            LblDetails.Text = "";

            try
            {
                var result = await CoverSearchService.SearchAsync(query, ApiKeyStore.SteamGridDbKey, cts.Token);

                // Se, enquanto esperávamos, o usuário iniciou OUTRA busca, esta resposta é velha: descarta.
                if (cts.IsCancellationRequested) return;

                foreach (var candidate in result.Candidates)
                {
                    // A miniatura é criada aqui (thread da UI) e só entra na lista se realmente decodificar.
                    candidate.Preview = CoverSearchService.CreatePreview(candidate.Bytes);
                    if (candidate.Preview != null)
                        _results.Add(candidate);
                }

                // O detalhe por fonte fica sempre visível: se a busca vier vazia, dá para ver o motivo.
                LblDetails.Text = string.Join("   ·   ", result.Notes);

                if (_results.Count > 0)
                {
                    LblStatus.Text = "Clique na capa que quiser e em \"Usar esta capa\" (ou dê duplo clique).";

                    // Já deixa a 1ª selecionada e com o foco: dá para escolher só com setas + Enter (ou com o controle).
                    LstCovers.SelectedIndex = 0;
                    LstCovers.Focus();
                }
                else if (result.AllSourcesFailed)
                {
                    LblStatus.Text = "Não consegui consultar as fontes de busca. Veja o motivo abaixo e confira sua internet. " +
                                     "Você ainda pode colar uma imagem copiada do navegador.";
                }
                else
                {
                    // Sem a chave do SteamGridDB só temos Steam e Wikipédia, que não cobrem jogos antigos/de console.
                    var tip = ApiKeyStore.SteamGridDbKey == null
                        ? "Dica: ative a \"Fonte extra: SteamGridDB\" (grátis), que cobre quase todos os jogos. "
                        : "";
                    LblStatus.Text = "Nenhuma capa encontrada automaticamente. " + tip +
                                     "Ou use \"Abrir busca no navegador\", copie a imagem e clique em \"Colar imagem copiada\".";
                }
            }
            catch (OperationCanceledException)
            {
                // Cancelada de propósito (nova busca ou janela fechada): nada a fazer.
            }
            catch (Exception ex)
            {
                if (!cts.IsCancellationRequested)
                    LblStatus.Text = $"Erro na busca: {ex.Message}";
            }
        }

        private async void Search_Click(object sender, RoutedEventArgs e) => await RunSearchAsync();

        private async void TxtQuery_KeyDown(object sender, KeyEventArgs e)
        {
            // Enter dentro da caixa de texto = buscar. Marcamos como tratado para o Enter NÃO acionar o
            // botão padrão ("Usar esta capa") ao mesmo tempo.
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await RunSearchAsync();
            }
        }

        // -------------------- Escolha --------------------

        private void LstCovers_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            BtnUse.IsEnabled = LstCovers.SelectedItem is CoverCandidate;
        }

        private void LstCovers_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            // Só vale se o duplo clique foi realmente sobre uma capa (e não no espaço vazio da lista).
            if (e.OriginalSource is DependencyObject source &&
                ItemsControlItemUnder(source) &&
                LstCovers.SelectedItem is CoverCandidate)
            {
                UseSelected_Click(sender, e);
            }
        }

        // Sobe na árvore a partir do que foi clicado e verifica se estamos dentro de um ListBoxItem.
        private static bool ItemsControlItemUnder(DependencyObject? element)
        {
            while (element != null)
            {
                if (element is System.Windows.Controls.ListBoxItem) return true;

                // VisualTreeHelper só aceita Visual/Visual3D; textos soltos (ex.: Run dentro de um TextBlock)
                // não são visuais e lançariam exceção, então para eles subimos pela árvore LÓGICA.
                element = element is Visual || element is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(element)
                    : LogicalTreeHelper.GetParent(element);
            }
            return false;
        }

        private void UseSelected_Click(object sender, RoutedEventArgs e)
        {
            if (LstCovers.SelectedItem is not CoverCandidate cover) return;

            SelectedCover = cover;
            DialogResult = true;
        }

        // -------------------- Plano B: imagem copiada / link / navegador --------------------

        private void PasteImage_Click(object sender, RoutedEventArgs e) => UseClipboard();

        // Ctrl+V na janela cola a imagem copiada, a menos que o foco esteja numa caixa de texto
        // (aí o Ctrl+V continua sendo o "colar texto" normal, por exemplo para o link).
        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);

            if (e.Key == Key.V &&
                (Keyboard.Modifiers & ModifierKeys.Control) != 0 &&
                Keyboard.FocusedElement is not System.Windows.Controls.TextBox)
            {
                e.Handled = true;
                UseClipboard();
            }
        }

        private void UseClipboard()
        {
            BitmapSource? image = null;
            string? text = null;

            try
            {
                if (Clipboard.ContainsImage())
                    image = Clipboard.GetImage();
                else if (Clipboard.ContainsText())
                    text = Clipboard.GetText();
            }
            catch (Exception ex)
            {
                // A área de transferência pode estar momentaneamente "travada" por outro programa.
                LblStatus.Text = $"Não consegui ler a área de transferência (tente de novo): {ex.Message}";
                return;
            }

            if (image != null)
            {
                AddClipboardImage(image);
                return;
            }

            // Se o que foi copiado é um link (ex.: "Copiar endereço da imagem"), usamos como o campo de link.
            if (!string.IsNullOrWhiteSpace(text) && text.Trim().StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                TxtUrl.Text = text.Trim();
                UseUrl_Click(this, new RoutedEventArgs());
                return;
            }

            LblStatus.Text = "Não há nenhuma imagem copiada. No navegador, clique com o botão direito na imagem e escolha \"Copiar imagem\".";
        }

        private void AddClipboardImage(BitmapSource image)
        {
            try
            {
                // Imagens copiadas de sites podem ser enormes (ex.: 3000x4500). O card do app é pequeno,
                // então reduzimos para no máximo 1000px de largura: arquivo menor no disco e menos RAM.
                const int maxWidth = 1000;
                if (image.PixelWidth > maxWidth)
                {
                    double scale = (double)maxWidth / image.PixelWidth;
                    image = new TransformedBitmap(image, new ScaleTransform(scale, scale));
                }

                // Convertemos para PNG (sem perdas) para gravar em arquivo.
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                using var stream = new MemoryStream();
                encoder.Save(stream);

                var candidate = new CoverCandidate
                {
                    Source = "Área de transferência",
                    Label = "Imagem copiada",
                    Bytes = stream.ToArray(),
                    Extension = ".png"
                };

                candidate.Preview = CoverSearchService.CreatePreview(candidate.Bytes);
                if (candidate.Preview == null)
                {
                    LblStatus.Text = "A imagem copiada não pôde ser lida. Tente copiar de novo.";
                    return;
                }

                // Entra no TOPO da lista e já selecionada: você confere a imagem e confirma com "Usar esta capa"
                // (assim um Ctrl+V sem querer não troca a capa direto).
                _results.Insert(0, candidate);
                LstCovers.SelectedIndex = 0;
                LstCovers.Focus();
                LblStatus.Text = "Imagem colada! Clique em \"Usar esta capa\" para aplicar.";
            }
            catch (Exception ex)
            {
                LblStatus.Text = $"Não consegui usar a imagem copiada: {ex.Message}";
            }
        }

        private async void UseUrl_Click(object sender, RoutedEventArgs e)
        {
            var url = TxtUrl.Text.Trim();
            if (url.Length == 0)
            {
                LblStatus.Text = "Cole primeiro o link (endereço) de uma imagem.";
                return;
            }

            BtnUseUrl.IsEnabled = false;
            LblStatus.Text = "Baixando imagem do link...";
            try
            {
                var cover = await CoverSearchService.DownloadFromUrlAsync(url, _lifetimeCts.Token);
                if (cover == null)
                {
                    LblStatus.Text = "Não consegui baixar uma imagem JPG ou PNG desse link. " +
                                     "Dica: use \"Copiar imagem\" no navegador e o botão \"Colar imagem copiada\".";
                    return;
                }

                cover.Preview = CoverSearchService.CreatePreview(cover.Bytes);
                if (cover.Preview == null)
                {
                    LblStatus.Text = "O arquivo baixado não é uma imagem válida.";
                    return;
                }

                // Mesmo comportamento da imagem colada: entra na lista para você conferir e confirmar.
                _results.Insert(0, cover);
                LstCovers.SelectedIndex = 0;
                LstCovers.Focus();
                LblStatus.Text = "Imagem baixada do link! Clique em \"Usar esta capa\" para aplicar.";
            }
            catch (OperationCanceledException)
            {
                // Janela fechada durante o download: ignora.
            }
            catch (Exception ex)
            {
                LblStatus.Text = $"Erro ao baixar: {ex.Message}";
            }
            finally
            {
                BtnUseUrl.IsEnabled = true;
            }
        }

        private void Browser_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // O mesmo que você faria à mão: pesquisar "nome do jogo cover" no Google Imagens.
                var term = Uri.EscapeDataString($"{TxtQuery.Text.Trim()} cover");
                Process.Start(new ProcessStartInfo($"https://www.google.com/search?tbm=isch&q={term}")
                {
                    UseShellExecute = true // necessário no .NET moderno para abrir a URL no navegador padrão
                });
            }
            catch (Exception ex)
            {
                LblStatus.Text = $"Não consegui abrir o navegador: {ex.Message}";
            }
        }

        // -------------------- Fonte extra: SteamGridDB --------------------

        private void ToggleExtra_Click(object sender, RoutedEventArgs e)
        {
            PanelExtra.Visibility = PanelExtra.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        }

        private async void SaveKey_Click(object sender, RoutedEventArgs e)
        {
            var key = TxtApiKey.Text.Trim();

            if (!ApiKeyStore.SaveSteamGridDbKey(key))
            {
                LblStatus.Text = "Não consegui salvar a chave. Tente de novo.";
                return;
            }

            // Já refaz a busca para você ver o efeito da chave na hora.
            LblStatus.Text = key.Length == 0 ? "Chave removida." : "Chave salva! Buscando de novo...";
            await RunSearchAsync();
        }

        private void GetKey_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo("https://www.steamgriddb.com/profile/preferences/api") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                LblStatus.Text = $"Não consegui abrir o navegador: {ex.Message}";
            }
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }

        // Sem barra de título (WindowStyle=None), então arrastar pelo título move a janela.
        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
                DragMove();
        }
    }
}

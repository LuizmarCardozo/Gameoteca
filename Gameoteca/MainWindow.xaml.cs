using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Gameoteca.Models;
using Gameoteca.Services;
using Gameoteca.ViewModels;

namespace Gameoteca
{
    public partial class MainWindow : Window
    {
        // ---------- Esconder na bandeja enquanto o jogo roda (Modo econômico) ----------
        private TrayService? _tray;
        private bool _hiddenToTray;

        // O jogo abriu: a janela some e o ícone da bandeja é o jeito de trazê-la de volta.
        private void Vm_GameSessionStarted(object? sender, string gameTitle)
        {
            _tray ??= new TrayService(
                onOpen: () => RestoreFromTray(manual: true),
                onExit: () =>
                {
                    _tray?.Dispose();
                    Application.Current.Shutdown();
                });

            // Se o ícone não puder ser criado, NÃO escondemos a janela: sem ele o usuário não teria como
            // reabrir o app enquanto o jogo roda (e a janela ficaria "perdida").
            if (!_tray.Show($"Gameoteca - {gameTitle} em execução")) return;

            _hiddenToTray = true;

            // Controle parado: o jogo é quem usa o controle agora, e não faz sentido gastar CPU lendo-o em segundo plano.
            App.JoystickService?.Stop();

            Hide();

            // Devolve ao Windows a memória que a Gameoteca ocupava, para o jogo usar (importante em PC de 2 GB).
            _ = Task.Run(PerformanceProfile.TrimMemory);
        }

        // O jogo fechou (normalmente ou por erro): a Gameoteca volta sozinha.
        private void Vm_GameSessionEnded(object? sender, EventArgs e) => RestoreFromTray(manual: false);

        private void RestoreFromTray(bool manual)
        {
            // Reabriu manualmente (clique no ícone) com o jogo ainda rodando: o usuário assumiu o controle.
            // Paramos de acompanhar o jogo, senão a janela "pularia" para frente quando ele fechasse mais tarde.
            if (manual && DataContext is MainViewModel vm)
                vm.EndSessionTracking();

            if (!_hiddenToTray) return;
            _hiddenToTray = false;

            _tray?.Hide();
            Show();

            if (WindowState == WindowState.Minimized)
                WindowState = _lastVisibleState;

            // O Windows nem sempre deixa um programa "roubar" o foco de outro. Ligar e desligar o Topmost
            // garante pelo menos que a janela apareça POR CIMA de tudo (inclusive do jogo que acabou de fechar).
            Topmost = true;
            Topmost = false;
            Activate();

            // Volta a ler o controle (foi parado ao esconder a janela).
            App.JoystickService?.Start();
        }

        // ---------- Estado da janela (tela cheia) ----------
        private bool _isFullScreen;
        private bool _wasMaximizedBeforeFullScreen;
        private WindowStyle _styleBeforeFullScreen = WindowStyle.SingleBorderWindow;
        private ResizeMode _resizeBeforeFullScreen = ResizeMode.CanResize;

        // Último estado em que a janela estava VISÍVEL (Normal/Maximized). Serve para lembrar "maximizada"
        // mesmo se o usuário fechar o app com a janela minimizada.
        private WindowState _lastVisibleState = WindowState.Normal;

        public MainWindow()
        {
            InitializeComponent();
            Loaded += MainWindow_Loaded;

            // Aplica tamanho/posição/modo salvos ANTES de a janela aparecer pela primeira vez
            // (se fosse depois, ela piscaria no tamanho padrão e só então pularia para o lugar certo).
            RestoreWindowSettings();

            PreviewKeyDown += MainWindow_PreviewKeyDown_FullScreen;
            StateChanged += (_, _) =>
            {
                if (WindowState != WindowState.Minimized) _lastVisibleState = WindowState;
            };
            Closing += (_, _) => SaveWindowSettings();

            // Libera o ícone da bandeja ao fechar (senão ele pode ficar "fantasma" até o mouse passar por cima).
            Closed += (_, _) => _tray?.Dispose();
        }

        // F11 alterna a tela cheia de qualquer lugar da janela.
        private void MainWindow_PreviewKeyDown_FullScreen(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F11)
            {
                e.Handled = true;
                ToggleFullScreen();
            }
        }

        private void ToggleFullScreen_Click(object sender, RoutedEventArgs e) => ToggleFullScreen();

        private void ToggleFullScreen()
        {
            SetFullScreen(!_isFullScreen);

            // Salva já (e não só ao fechar): se o app for encerrado de forma abrupta, a escolha não se perde.
            SaveWindowSettings();
        }

        private void SetFullScreen(bool enable, bool? wasMaximized = null)
        {
            if (enable == _isFullScreen) return;

            if (enable)
            {
                // Guardamos como a janela estava para devolvê-la igual ao sair da tela cheia.
                _wasMaximizedBeforeFullScreen = wasMaximized ?? (WindowState == WindowState.Maximized);
                _styleBeforeFullScreen = WindowStyle;
                _resizeBeforeFullScreen = ResizeMode;

                // A ordem importa: voltar a Normal ANTES de trocar o estilo e maximizar de novo.
                // Se a janela já estava maximizada e só trocássemos o estilo, o Windows manteria o tamanho
                // da "área útil" e a barra de tarefas continuaria aparecendo. Sem borda + sem redimensionar +
                // maximizada = cobre o monitor inteiro (o Windows então esconde a barra de tarefas sozinho).
                WindowState = WindowState.Normal;
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                WindowState = WindowState.Maximized;
                _isFullScreen = true;
            }
            else
            {
                _isFullScreen = false;
                WindowState = WindowState.Normal;
                WindowStyle = _styleBeforeFullScreen;
                ResizeMode = _resizeBeforeFullScreen;
                if (_wasMaximizedBeforeFullScreen)
                    WindowState = WindowState.Maximized;
            }

            BtnFullScreen.ToolTip = _isFullScreen ? "Sair da tela cheia (F11)" : "Tela cheia (F11)";
        }

        // ---------- Lembrar como o usuário deixou a janela ----------
        private void RestoreWindowSettings()
        {
            var saved = WindowSettingsStore.Load();
            if (saved == null) return; // primeira execução: vale o padrão do XAML (centralizada, 1100x720)

            if (saved.Left is double left && saved.Top is double top &&
                saved.Width is double width && saved.Height is double height &&
                double.IsFinite(left) && double.IsFinite(top) && double.IsFinite(width) && double.IsFinite(height))
            {
                // Nunca maior que a área total de telas, nem menor que o mínimo da janela.
                width = Math.Clamp(width, MinWidth, Math.Max(MinWidth, SystemParameters.VirtualScreenWidth));
                height = Math.Clamp(height, MinHeight, Math.Max(MinHeight, SystemParameters.VirtualScreenHeight));

                // Proteção importante: se você usava um 2º monitor que não está mais ligado (ou mudou a
                // resolução), a posição salva ficaria FORA da tela e a janela abriria "invisível".
                // Só usamos a posição se uma parte razoável dela cair dentro de alguma tela atual.
                var windowRect = new Rect(left, top, width, height);
                var screens = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                                       SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
                var visible = Rect.Intersect(windowRect, screens);

                if (!visible.IsEmpty && visible.Width >= 120 && visible.Height >= 80)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual;
                    Left = left;
                    Top = top;
                    Width = width;
                    Height = height;
                }
            }

            switch (saved.Mode)
            {
                case WindowDisplayMode.Maximized:
                    WindowState = WindowState.Maximized;
                    break;
                case WindowDisplayMode.FullScreen:
                    SetFullScreen(true, saved.WasMaximizedBeforeFullScreen);
                    break;
            }
        }

        private void SaveWindowSettings()
        {
            try
            {
                // Maximizada/minimizada: Left/Top/Width/Height já não são o tamanho "normal" (Minimizada até
                // dá -32000). RestoreBounds guarda o tamanho normal para onde a janela volta ao restaurar.
                Rect bounds = WindowState == WindowState.Normal
                    ? new Rect(Left, Top, Width, Height)
                    : RestoreBounds;

                var mode = WindowDisplayMode.Normal;
                if (_isFullScreen)
                    mode = WindowDisplayMode.FullScreen;
                else if (WindowState == WindowState.Maximized ||
                         (WindowState == WindowState.Minimized && _lastVisibleState == WindowState.Maximized))
                    mode = WindowDisplayMode.Maximized;

                var settings = new WindowSettings
                {
                    Mode = mode,
                    WasMaximizedBeforeFullScreen = _wasMaximizedBeforeFullScreen
                };

                if (!bounds.IsEmpty &&
                    double.IsFinite(bounds.Left) && double.IsFinite(bounds.Top) &&
                    double.IsFinite(bounds.Width) && double.IsFinite(bounds.Height))
                {
                    settings.Left = bounds.Left;
                    settings.Top = bounds.Top;
                    settings.Width = bounds.Width;
                    settings.Height = bounds.Height;
                }

                WindowSettingsStore.Save(settings);
            }
            catch
            {
                // Falhar ao lembrar o tamanho da janela nunca deve impedir o app de fechar.
            }
        }

        // ---------- Duplo clique para jogar ----------
        private DateTime _lastDoubleClickLaunch = DateTime.MinValue;

        private void GamesList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            // Só o botão ESQUERDO abre o jogo (o MouseDoubleClick também dispara para o direito/meio).
            if (e.ChangedButton != MouseButton.Left) return;
            if (DataContext is not MainViewModel vm) return;

            // Descobre EM QUAL CARD foi o duplo clique, subindo na árvore a partir do elemento clicado.
            // Isso garante que:
            //  - duplo clique no espaço vazio da lista ou na barra de rolagem NÃO abre nada;
            //  - abrimos o jogo que foi realmente clicado (e não "o que estiver selecionado").
            var container = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
            if (container?.DataContext is not GameItem game) return;

            e.Handled = true;

            // Proteção contra abrir o MESMO jogo duas vezes: quem clica rápido demais (dois duplos cliques
            // seguidos) abriria duas instâncias do jogo/emulador. Ignoramos um novo duplo clique que
            // chegue em menos de 2 segundos do anterior.
            var now = DateTime.UtcNow;
            if ((now - _lastDoubleClickLaunch).TotalSeconds < 2) return;
            _lastDoubleClickLaunch = now;

            // Reaproveita o MESMO comando do Enter e do botão A do controle: um único caminho de
            // lançamento (atalhos Steam/Epic, emuladores, .exe...), sem lógica duplicada.
            if (vm.PlaySelectedCommand.CanExecute(game))
                vm.PlaySelectedCommand.Execute(game);
        }

        // Sobe na árvore até achar um elemento do tipo T (ou null). Elementos "visuais" sobem pela árvore
        // visual; textos soltos (ex.: Run dentro de um TextBlock) não são visuais e fariam o
        // VisualTreeHelper lançar exceção, então esses sobem pela árvore LÓGICA.
        private static T? FindAncestor<T>(DependencyObject? element) where T : DependencyObject
        {
            while (element != null)
            {
                if (element is T match) return match;

                element = element is Visual || element is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(element)
                    : LogicalTreeHelper.GetParent(element);
            }
            return null;
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            if (DataContext is MainViewModel vm)
            {
                // "-=" antes de "+=": garante UMA única assinatura mesmo que o Loaded dispare de novo
                // (a janela agora é escondida e reexibida), senão cada evento rodaria duas vezes.
                vm.OpenContextMenuRequested -= Vm_OpenContextMenuRequested;
                vm.GameSessionStarted -= Vm_GameSessionStarted;
                vm.GameSessionEnded -= Vm_GameSessionEnded;

                vm.OpenContextMenuRequested += Vm_OpenContextMenuRequested;
                vm.GameSessionStarted += Vm_GameSessionStarted;
                vm.GameSessionEnded += Vm_GameSessionEnded;
            }

            // Foca a aba principal logo ao abrir para não precisar de mouse!
            MainTabControl.Focus();
        }

        private void Vm_OpenContextMenuRequested(object? sender, EventArgs e)
        {
            if (MainTabControl.SelectedIndex == 0 && GamesList.SelectedItem != null)
                OpenMenu(GamesList, GamesList.SelectedItem);
            else if (MainTabControl.SelectedIndex == 1 && EmulatorsList.SelectedItem != null)
                OpenMenu(EmulatorsList, EmulatorsList.SelectedItem);
            else if (MainTabControl.SelectedIndex == 2 && MappingsGrid.SelectedItem != null)
                OpenMenu(MappingsGrid, MappingsGrid.SelectedItem);
        }

        private void OpenMenu(ItemsControl control, object item)
        {
            control.Dispatcher.InvokeAsync(() =>
            {
                if (control is ListBox listBox) listBox.ScrollIntoView(item);
                else if (control is DataGrid dataGrid) dataGrid.ScrollIntoView(item);

                control.Dispatcher.InvokeAsync(() =>
                {
                    var container = control.ItemContainerGenerator.ContainerFromItem(item) as FrameworkElement;
                    if (container != null && container.ContextMenu != null)
                    {
                        container.Focus();
                        container.ContextMenu.PlacementTarget = container;
                        container.ContextMenu.Placement = PlacementMode.Center;

                        container.ContextMenu.Opened -= ContextMenu_Opened;
                        container.ContextMenu.Closed -= ContextMenu_Closed;
                        container.ContextMenu.Opened += ContextMenu_Opened;
                        container.ContextMenu.Closed += ContextMenu_Closed;

                        container.ContextMenu.IsOpen = true;
                    }
                }, System.Windows.Threading.DispatcherPriority.Background);
            });
        }

        private void ContextMenu_Opened(object sender, RoutedEventArgs e)
        {
            MainViewModel.IsContextMenuOpen = true;
            Dispatcher.InvokeAsync(() =>
            {
                Gameoteca.ViewModels.KeyboardSimulator.PressKey(Gameoteca.ViewModels.KeyboardSimulator.VK_DOWN);
            }, System.Windows.Threading.DispatcherPriority.ContextIdle);
        }

        private void ContextMenu_Closed(object sender, RoutedEventArgs e)
        {
            MainViewModel.IsContextMenuOpen = false;
        }

        private void MappingsGrid_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            DependencyObject dep = (DependencyObject)e.OriginalSource;
            while ((dep != null) && !(dep is DataGridRow))
            {
                dep = VisualTreeHelper.GetParent(dep);
            }

            if (dep is DataGridRow row)
            {
                row.IsSelected = true;
            }
        }

        private void MappingsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
        }

        // AS DUAS FUNÇÕES QUE FALTAVAM PARA OS ERROS SUMIREM:

        // 1. Pular dos botões de cima para as Abas apertando "BAIXO"
        private void HeaderButton_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Down)
            {
                var item = MainTabControl.ItemContainerGenerator.ContainerFromIndex(MainTabControl.SelectedIndex) as UIElement;
                item?.Focus();
                e.Handled = true;
            }
        }

        // 2. Pular das Abas para os botões de cima apertando "CIMA"
        private void MainTabControl_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Up && e.OriginalSource is TabItem)
            {
                if (BtnMap != null)
                {
                    BtnMap.Focus();
                    e.Handled = true;
                }
            }
        }
    }
}
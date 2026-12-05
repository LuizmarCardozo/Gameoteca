using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Gameoteca.Services
{
    /// <summary>Uma capa encontrada na internet, já baixada na memória (para mostrar na janela de escolha).</summary>
    public class CoverCandidate
    {
        /// <summary>De onde veio (Steam, Wikipédia, Link, Área de transferência).</summary>
        public string Source { get; init; } = "";

        /// <summary>Nome do jogo/página de onde a imagem saiu (ajuda a conferir se é o jogo certo).</summary>
        public string Label { get; init; } = "";

        /// <summary>Bytes da imagem original, exatamente como foi baixada (é isso que será gravado em disco).</summary>
        public byte[] Bytes { get; init; } = Array.Empty<byte>();

        /// <summary>Extensão detectada pelo CONTEÚDO do arquivo (.jpg, .png, .gif ou .bmp).</summary>
        public string Extension { get; init; } = ".jpg";

        /// <summary>Miniatura leve só para exibir na janela (a original fica em Bytes).</summary>
        public ImageSource? Preview { get; set; }
    }

    public class CoverSearchResult
    {
        public List<CoverCandidate> Candidates { get; } = new();

        /// <summary>True quando NENHUMA fonte respondeu (provavelmente sem internet).</summary>
        public bool AllSourcesFailed { get; set; }

        /// <summary>
        /// Um resumo por fonte, ex.: "Steam: 3 jogo(s) na loja, 0 com capa". Aparece na janela para
        /// que, se a busca vier vazia, dê para ver POR QUÊ (antes os erros eram engolidos em silêncio).
        /// </summary>
        public List<string> Notes { get; } = new();
    }

    /// <summary>
    /// Busca capas de jogos na internet. Fontes:
    ///  - SteamGridDB (OPCIONAL, precisa de uma chave gratuita do próprio usuário): banco de capas feito
    ///    pela comunidade, com capas verticais 600x900 de jogos de PC, consoles, antigos e fora da Steam.
    ///    É a melhor fonte; as duas abaixo funcionam sem chave.
    ///  - Loja da Steam: ótima para jogos de PC; entrega capa vertical 600x900, o formato do card.
    ///  - Wikipédia: a imagem principal do artigo de um jogo costuma ser a capa da caixa; cobre consoles.
    /// Pinterest NÃO é usado: a API dele exige app aprovado + login OAuth e restringe a busca de pins;
    /// raspar o site é proibido pelos termos.
    /// Por que não "pegar a 1ª imagem do Google"? O Google não oferece API gratuita para isso e raspar a
    /// página dele quebra toda hora (e viola os termos de uso). Para os casos em que estas fontes não
    /// têm o jogo, a janela permite colar uma imagem copiada do navegador ou o link dela.
    /// </summary>
    public static class CoverSearchService
    {
        private const long MaxImageBytes = 8L * 1024 * 1024; // recusa arquivos gigantes (proteção de RAM e de rede)
        private const int MaxResultsPerSource = 6;

        // Endereços alternativos da CDN da Steam: se o primeiro falhar, tenta o segundo.
        private static readonly string[] SteamImageHosts =
        {
            "https://cdn.cloudflare.steamstatic.com",
            "https://cdn.akamai.steamstatic.com"
        };

        // HttpClient deve ser UM só para o app inteiro (static). Criar um novo a cada busca esgota as
        // conexões do sistema (socket exhaustion) e é mais lento por refazer a conexão segura (TLS) toda vez.
        private static readonly HttpClient Http = CreateClient();

        private static HttpClient CreateClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            // A Wikipédia exige um User-Agent que identifique o app; sem isso pode bloquear a requisição.
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Gameoteca/1.0 (launcher de jogos para Windows)");
            return client;
        }

        /// <summary>Pasta onde as capas baixadas ficam (junto do library.json).</summary>
        public static string CoversDirectory { get; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Gameoteca", "Covers");

        // Resultado parcial de UMA fonte, preenchido pelos métodos de busca abaixo.
        private sealed class SourceOutcome
        {
            public string Name { get; init; } = "";
            public List<CoverCandidate> Items { get; } = new();
            public string Detail { get; set; } = "";
            public bool Failed { get; set; }

            // Último motivo de falha ao baixar uma imagem (para explicar "achei o jogo mas não veio capa").
            public string? DownloadError { get; set; }
        }

        // ------------------------------------------------------------------
        // Busca
        // ------------------------------------------------------------------

        /// <summary>
        /// Tira do nome o "lixo" típico de arquivo de ROM, como "(USA)", "[!]" ou "(Rev 1)",
        /// que atrapalha a busca ("Super Mario World (USA)" -> "Super Mario World").
        /// </summary>
        public static string CleanTitle(string title)
        {
            var cleaned = Regex.Replace(title ?? "", @"\s*[\(\[][^\)\]]*[\)\]]", " ");
            cleaned = cleaned.Replace('_', ' ');
            cleaned = Regex.Replace(cleaned, @"\s{2,}", " ").Trim();
            return cleaned.Length > 0 ? cleaned : (title ?? "").Trim();
        }

        public static async Task<CoverSearchResult> SearchAsync(string title, string? steamGridDbKey, CancellationToken ct)
        {
            var result = new CoverSearchResult();
            var sources = new List<Task<SourceOutcome>>();

            // O SteamGridDB vem PRIMEIRO na lista (melhores capas) e só participa se houver chave.
            if (!string.IsNullOrWhiteSpace(steamGridDbKey))
                sources.Add(RunSourceAsync("SteamGridDB", o => SearchSteamGridDbAsync(title, steamGridDbKey!, o, ct), ct));
            else
                result.Notes.Add("SteamGridDB: desativado (sem chave; veja \"Fonte extra\" abaixo)");

            sources.Add(RunSourceAsync("Steam", o => SearchSteamAsync(title, o, ct), ct));
            sources.Add(RunSourceAsync("Wikipédia", o => SearchWikipediaAsync(title, o, ct), ct));

            // Todas as fontes são consultadas AO MESMO TEMPO (paralelo): o tempo total é o da mais lenta,
            // e não a soma delas.
            var outcomes = await Task.WhenAll(sources);

            foreach (var outcome in outcomes)
            {
                result.Candidates.AddRange(outcome.Items);
                result.Notes.Add($"{outcome.Name}: {outcome.Detail}");
            }

            // "Failed" = a fonte deu erro (sem rede, site fora do ar...). Diferente de "respondeu sem resultado".
            result.AllSourcesFailed = outcomes.All(o => o.Failed);
            return result;
        }

        // Garante que uma fonte com problema não derrube a outra, e ANOTA o motivo em vez de engoli-lo.
        private static async Task<SourceOutcome> RunSourceAsync(string name, Func<SourceOutcome, Task> search, CancellationToken ct)
        {
            var outcome = new SourceOutcome { Name = name };
            try
            {
                await search(outcome);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw; // o USUÁRIO cancelou (fechou a janela/buscou de novo): propaga
            }
            catch (Exception ex)
            {
                outcome.Failed = true;
                outcome.Detail = $"falhou ({Describe(ex)})";
                Debug.WriteLine($"[Capas] {name} falhou: {ex}");
            }
            return outcome;
        }

        // Texto curto e legível para o erro. O timeout do HttpClient chega como "TaskCanceledException".
        private static string Describe(Exception ex)
        {
            if (ex is TaskCanceledException || ex is OperationCanceledException) return "tempo esgotado";

            var message = ex.InnerException?.Message ?? ex.Message;
            return message.Length > 110 ? message[..110] + "..." : message;
        }

        private static async Task SearchSteamGridDbAsync(string title, string apiKey, SourceOutcome outcome, CancellationToken ct)
        {
            // Passo 1: descobrir quais jogos do catálogo combinam com o nome digitado.
            var searchUrl = $"https://www.steamgriddb.com/api/v2/search/autocomplete/{Uri.EscapeDataString(title)}";
            using var searchJson = await GetJsonAsync(searchUrl, ct, apiKey);

            var games = new List<(int Id, string Name)>();
            if (searchJson.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in data.EnumerateArray())
                {
                    if (games.Count >= 3) break; // os 3 primeiros bastam (o mais provável vem primeiro)
                    if (!item.TryGetProperty("id", out var idProp) || !idProp.TryGetInt32(out int id)) continue;

                    string name = item.TryGetProperty("name", out var nameProp) ? nameProp.GetString() ?? "" : "";
                    games.Add((id, name));
                }
            }

            if (games.Count == 0)
            {
                outcome.Detail = "jogo não encontrado no catálogo";
                return;
            }

            // Passo 2: para cada jogo, pegar as capas VERTICAIS (grids 600x900 e parecidos), só JPG/PNG
            // (o WPF não lê WebP em todo Windows), sem animadas e sem conteúdo adulto/humor.
            var gridLists = await Task.WhenAll(games.Select(g => GetSteamGridDbGridsAsync(g.Id, g.Name, apiKey, ct)));
            var grids = gridLists.SelectMany(list => list).Take(9).ToList();

            // Passo 3: baixar todas em paralelo.
            var downloads = await Task.WhenAll(grids.Select(async grid =>
            {
                var image = await TryDownloadImageAsync(grid.Url, ct, outcome);
                return image == null ? null : new CoverCandidate
                {
                    Source = "SteamGridDB",
                    Label = grid.Label,
                    Bytes = image.Value.Bytes,
                    Extension = image.Value.Extension
                };
            }));
            outcome.Items.AddRange(downloads.Where(c => c != null).Select(c => c!));

            outcome.Detail = $"{games.Count} jogo(s), {grids.Count} capa(s) listada(s), {outcome.Items.Count} baixada(s)";
            if (outcome.Items.Count == 0 && outcome.DownloadError != null)
                outcome.Detail += $" (download: {outcome.DownloadError})";
        }

        private static async Task<List<(string Url, string Label)>> GetSteamGridDbGridsAsync(int gameId, string gameName, string apiKey, CancellationToken ct)
        {
            var url = $"https://www.steamgriddb.com/api/v2/grids/game/{gameId}" +
                      "?dimensions=600x900,342x482,660x930&types=static&mimes=image/png,image/jpeg&nsfw=false&humor=false";
            using var json = await GetJsonAsync(url, ct, apiKey);

            var grids = new List<(string Url, string Label)>();
            if (json.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            {
                foreach (var grid in data.EnumerateArray())
                {
                    if (grids.Count >= 3) break; // até 3 capas por jogo (a API já devolve as mais bem avaliadas primeiro)
                    var gridUrl = grid.TryGetProperty("url", out var u) ? u.GetString() : null;
                    if (string.IsNullOrEmpty(gridUrl)) continue;

                    grids.Add((gridUrl, gameName));
                }
            }
            return grids;
        }

        private static async Task SearchSteamAsync(string title, SourceOutcome outcome, CancellationToken ct)
        {
            var url = $"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(title)}&l=portuguese&cc=BR";
            using var json = await GetJsonAsync(url, ct);

            var games = new List<(int Id, string Name)>();
            if (json.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in items.EnumerateArray())
                {
                    if (games.Count >= MaxResultsPerSource) break;
                    if (!item.TryGetProperty("id", out var idProp) || !idProp.TryGetInt32(out int id)) continue;

                    string name = item.TryGetProperty("name", out var nameProp) ? nameProp.GetString() ?? "" : "";
                    games.Add((id, name));
                }
            }

            if (games.Count == 0)
            {
                // Comum para jogos que não estão à venda na Steam (ex.: muitos jogos antigos da EA).
                outcome.Detail = "esse jogo não está na loja";
                return;
            }

            // Baixa as capas de todos os resultados em paralelo.
            var downloads = await Task.WhenAll(games.Select(g => DownloadSteamCoverAsync(g.Id, g.Name, outcome, ct)));
            outcome.Items.AddRange(downloads.Where(c => c != null).Select(c => c!));

            outcome.Detail = $"{games.Count} jogo(s) na loja, {outcome.Items.Count} com capa";
            if (outcome.Items.Count == 0 && outcome.DownloadError != null)
                outcome.Detail += $" (download: {outcome.DownloadError})";
        }

        private static async Task<CoverCandidate?> DownloadSteamCoverAsync(int appId, string name, SourceOutcome outcome, CancellationToken ct)
        {
            foreach (var host in SteamImageHosts)
            {
                var image = await TryDownloadImageAsync($"{host}/steam/apps/{appId}/library_600x900.jpg", ct, outcome);
                if (image != null)
                {
                    return new CoverCandidate
                    {
                        Source = "Steam",
                        Label = name,
                        Bytes = image.Value.Bytes,
                        Extension = image.Value.Extension
                    };
                }
            }
            return null; // jogo sem capa vertical na Steam: simplesmente não aparece na lista
        }

        private static async Task SearchWikipediaAsync(string title, SourceOutcome outcome, CancellationToken ct)
        {
            // Tentamos primeiro "nome + video game" (acha o artigo do JOGO e não de filme/livro homônimo).
            // Se nada vier, tentamos só o nome, pois a busca da Wikipédia às vezes se confunde com termos extras.
            var pages = new List<(int Index, string Title, string ThumbUrl)>();
            foreach (var searchText in new[] { title + " video game", title })
            {
                pages = await QueryWikipediaPagesAsync(searchText, ct);
                if (pages.Count > 0) break;
            }

            if (pages.Count == 0)
            {
                outcome.Detail = "nenhum artigo com imagem";
                return;
            }

            var downloads = await Task.WhenAll(pages.Select(async p =>
            {
                var image = await TryDownloadImageAsync(p.ThumbUrl, ct, outcome);
                return image == null ? null : new CoverCandidate
                {
                    Source = "Wikipédia",
                    Label = p.Title,
                    Bytes = image.Value.Bytes,
                    Extension = image.Value.Extension
                };
            }));
            outcome.Items.AddRange(downloads.Where(c => c != null).Select(c => c!));

            outcome.Detail = $"{pages.Count} artigo(s), {outcome.Items.Count} imagem(ns) baixada(s)";
            if (outcome.Items.Count == 0 && outcome.DownloadError != null)
                outcome.Detail += $" (download: {outcome.DownloadError})";
        }

        private static async Task<List<(int Index, string Title, string ThumbUrl)>> QueryWikipediaPagesAsync(string searchText, CancellationToken ct)
        {
            // generator=search procura artigos; prop=pageimages devolve a imagem principal de cada um (miniatura de 500px).
            var url = "https://en.wikipedia.org/w/api.php?action=query&format=json&generator=search" +
                      $"&gsrsearch={Uri.EscapeDataString(searchText)}&gsrnamespace=0&gsrlimit={MaxResultsPerSource}" +
                      "&prop=pageimages&piprop=thumbnail&pithumbsize=500";
            using var json = await GetJsonAsync(url, ct);

            var pages = new List<(int Index, string Title, string ThumbUrl)>();
            if (json.RootElement.TryGetProperty("query", out var query) &&
                query.TryGetProperty("pages", out var pagesElement) &&
                pagesElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var entry in pagesElement.EnumerateObject())
                {
                    var page = entry.Value;
                    if (!page.TryGetProperty("thumbnail", out var thumb) || !thumb.TryGetProperty("source", out var src)) continue;

                    var thumbUrl = src.GetString();
                    if (string.IsNullOrEmpty(thumbUrl)) continue;

                    // "index" é a posição na lista de relevância da busca (o JSON vem desordenado).
                    int index = page.TryGetProperty("index", out var idx) && idx.TryGetInt32(out var parsed) ? parsed : int.MaxValue;
                    string pageTitle = page.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
                    pages.Add((index, pageTitle, thumbUrl));
                }
            }

            return pages.OrderBy(p => p.Index).ToList();
        }

        // ------------------------------------------------------------------
        // Download por link colado pelo usuário
        // ------------------------------------------------------------------

        /// <summary>Baixa uma imagem de um link. Devolve null se não for um link de imagem JPG/PNG/GIF/BMP válido.</summary>
        public static async Task<CoverCandidate?> DownloadFromUrlAsync(string url, CancellationToken ct)
        {
            // Só aceitamos http/https: impede, por exemplo, "file:///..." ou outros esquemas estranhos.
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                return null;

            var image = await TryDownloadImageAsync(uri.AbsoluteUri, ct, null);
            if (image == null) return null;

            return new CoverCandidate
            {
                Source = "Link",
                Label = uri.Host,
                Bytes = image.Value.Bytes,
                Extension = image.Value.Extension
            };
        }

        // ------------------------------------------------------------------
        // Rede (auxiliares)
        // ------------------------------------------------------------------
        private readonly record struct DownloadedImage(byte[] Bytes, string Extension);

        private static async Task<JsonDocument> GetJsonAsync(string url, CancellationToken ct, string? bearerToken = null)
        {
            // HttpRequestMessage (em vez de GetAsync direto) porque a chave vai num cabeçalho SÓ desta requisição:
            // se fosse nos cabeçalhos padrão do HttpClient, seria enviada também para a Steam e a Wikipédia.
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (bearerToken != null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);

            using var response = await Http.SendAsync(request, ct);

            if (bearerToken != null && (int)response.StatusCode is 401 or 403)
                throw new HttpRequestException($"chave recusada (HTTP {(int)response.StatusCode}); confira se copiou a chave inteira");

            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        }

        private static async Task<DownloadedImage?> TryDownloadImageAsync(string url, CancellationToken ct, SourceOutcome? outcome)
        {
            try
            {
                // ResponseHeadersRead: devolve assim que os cabeçalhos chegam, ANTES de baixar o corpo.
                // Assim podemos recusar um arquivo gigante pelo Content-Length sem gastar a banda/RAM dele.
                using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!response.IsSuccessStatusCode)
                {
                    if (outcome != null) outcome.DownloadError = $"HTTP {(int)response.StatusCode}";
                    return null;
                }
                if (response.Content.Headers.ContentLength > MaxImageBytes)
                {
                    if (outcome != null) outcome.DownloadError = "imagem grande demais";
                    return null;
                }

                var bytes = await response.Content.ReadAsByteArrayAsync(ct);
                if (bytes.Length == 0 || bytes.Length > MaxImageBytes)
                {
                    if (outcome != null) outcome.DownloadError = "imagem vazia ou grande demais";
                    return null;
                }

                // Descobrimos o tipo pelo CONTEÚDO (os primeiros bytes), não pelo cabeçalho nem pela extensão
                // do link: muitos sites mentem ou usam "application/octet-stream". Isso também rejeita páginas
                // HTML coladas por engano (não são imagem).
                var extension = DetectExtension(bytes);
                if (extension == null)
                {
                    if (outcome != null) outcome.DownloadError = "formato não suportado (use JPG/PNG)";
                    return null;
                }
                return new DownloadedImage(bytes, extension);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (outcome != null) outcome.DownloadError = Describe(ex);
                Debug.WriteLine($"[Capas] Falha ao baixar '{url}': {ex.Message}");
                return null;
            }
        }

        // "Assinaturas" (magic numbers): os primeiros bytes de cada formato de imagem são sempre os mesmos.
        // Só aceitamos formatos que o WPF lê nativamente (WebP, por exemplo, não é lido em todo Windows).
        private static string? DetectExtension(byte[] b)
        {
            if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return ".jpg";
            if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return ".png";
            if (b.Length >= 4 && b[0] == 'G' && b[1] == 'I' && b[2] == 'F' && b[3] == '8') return ".gif";
            if (b.Length >= 2 && b[0] == 'B' && b[1] == 'M') return ".bmp";
            return null;
        }

        // ------------------------------------------------------------------
        // Miniatura para a janela de escolha
        // ------------------------------------------------------------------

        /// <summary>
        /// Cria uma miniatura leve (200px de largura) a partir dos bytes. Mostrar 12 capas de 600x900 em
        /// tamanho cheio gastaria ~25 MB à toa; a miniatura gasta uma fração disso.
        /// </summary>
        public static ImageSource? CreatePreview(byte[] bytes)
        {
            try
            {
                using var stream = new MemoryStream(bytes);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.StreamSource = stream;
                bitmap.DecodePixelWidth = 200;
                bitmap.CacheOption = BitmapCacheOption.OnLoad; // lê tudo agora, antes de o stream ser fechado
                bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            catch
            {
                return null; // bytes que parecem imagem mas não decodificam: o candidato é descartado
            }
        }

        // ------------------------------------------------------------------
        // Gravação em disco
        // ------------------------------------------------------------------

        /// <summary>
        /// Grava a capa escolhida e devolve o caminho do arquivo (que vai para GameItem.ImagePath).
        /// O nome inclui o Id do jogo + um número único (ticks) de propósito: se reaproveitássemos sempre o
        /// mesmo nome, o ImagePath continuaria idêntico, o WPF não perceberia a mudança e a tela
        /// seguiria mostrando a capa antiga.
        /// </summary>
        public static string SaveCover(Guid gameId, byte[] bytes, string extension)
        {
            Directory.CreateDirectory(CoversDirectory);

            // Apaga as capas baixadas anteriormente DESTE jogo (evita acumular lixo no disco a cada troca).
            DeleteCoverFiles(gameId);

            var path = Path.Combine(CoversDirectory, $"{gameId}-{DateTime.UtcNow.Ticks}{extension}");
            File.WriteAllBytes(path, bytes);
            return path;
        }

        /// <summary>Apaga as capas baixadas de um jogo. Só mexe na pasta Covers (nunca nas imagens que o usuário escolheu).</summary>
        public static void DeleteCoverFiles(Guid gameId)
        {
            try
            {
                if (!Directory.Exists(CoversDirectory)) return;
                foreach (var file in Directory.EnumerateFiles(CoversDirectory, $"{gameId}-*"))
                {
                    try { File.Delete(file); } catch { /* arquivo em uso: fica para a próxima */ }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Capas] Falha ao limpar capas: {ex.Message}");
            }
        }

        /// <summary>Apaga todas as capas baixadas (usado no "Resetar configurações").</summary>
        public static void DeleteAllCovers()
        {
            try
            {
                if (Directory.Exists(CoversDirectory))
                    Directory.Delete(CoversDirectory, recursive: true);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Capas] Falha ao apagar pasta de capas: {ex.Message}");
            }
        }
    }
}

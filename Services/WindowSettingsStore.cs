using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Gameoteca.Services
{
    public enum WindowDisplayMode { Normal, Maximized, FullScreen }

    /// <summary>Como o usuário deixou a janela principal na última vez.</summary>
    public class WindowSettings
    {
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public WindowDisplayMode Mode { get; set; } = WindowDisplayMode.Normal;

        // Tamanho e posição da janela no estado NORMAL (é para onde ela volta ao sair de maximizada/tela cheia).
        public double? Left { get; set; }
        public double? Top { get; set; }
        public double? Width { get; set; }
        public double? Height { get; set; }

        // Ao sair da tela cheia, volta para "maximizada" ou "normal"? Guardamos de onde ela veio.
        public bool WasMaximizedBeforeFullScreen { get; set; }
    }

    /// <summary>Lê e grava window.json em %AppData%\Gameoteca (junto da biblioteca).</summary>
    public static class WindowSettingsStore
    {
        private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

        private static readonly string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Gameoteca", "window.json");

        /// <summary>Devolve null na primeira execução (ou se o arquivo estiver ilegível): aí vale o padrão do XAML.</summary>
        public static WindowSettings? Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return null;
                return JsonSerializer.Deserialize<WindowSettings>(File.ReadAllText(FilePath));
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Janela] Falha ao ler configurações: {ex.Message}");
                return null;
            }
        }

        public static void Save(WindowSettings settings)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);

                // Gravação em arquivo temporário + troca: se o PC desligar no meio, o arquivo antigo fica íntegro.
                var temp = FilePath + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(settings, JsonOpts));
                File.Move(temp, FilePath, overwrite: true);
            }
            catch (Exception ex)
            {
                // Não conseguir salvar o tamanho da janela não é grave: só não será lembrado desta vez.
                Debug.WriteLine($"[Janela] Falha ao salvar configurações: {ex.Message}");
            }
        }
    }
}

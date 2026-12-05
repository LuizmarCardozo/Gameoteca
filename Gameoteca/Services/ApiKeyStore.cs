using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace Gameoteca.Services
{
    /// <summary>
    /// Guarda a chave de API do SteamGridDB (opcional, gratuita), informada pelo próprio usuário.
    /// Fica em %AppData%\Gameoteca\apikeys.json, uma pasta que só a sua conta do Windows acessa.
    /// A chave NÃO vai embutida no programa: ela é pessoal (cada usuário tem o seu limite de uso).
    /// </summary>
    public static class ApiKeyStore
    {
        private sealed class KeysFile
        {
            public string? SteamGridDbKey { get; set; }
        }

        private static readonly string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Gameoteca", "apikeys.json");

        /// <summary>A chave salva (null se não houver). Lida do disco a cada acesso: é raro e barato.</summary>
        public static string? SteamGridDbKey
        {
            get
            {
                try
                {
                    if (!File.Exists(FilePath)) return null;
                    var key = JsonSerializer.Deserialize<KeysFile>(File.ReadAllText(FilePath))?.SteamGridDbKey;
                    return string.IsNullOrWhiteSpace(key) ? null : key.Trim();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[Chaves] Falha ao ler: {ex.Message}");
                    return null;
                }
            }
        }

        /// <summary>Salva a chave (texto vazio apaga). Devolve false se não conseguiu gravar.</summary>
        public static bool SaveSteamGridDbKey(string? key)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var file = new KeysFile { SteamGridDbKey = string.IsNullOrWhiteSpace(key) ? null : key.Trim() };
                File.WriteAllText(FilePath, JsonSerializer.Serialize(file));
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Chaves] Falha ao salvar: {ex.Message}");
                return false;
            }
        }
    }
}

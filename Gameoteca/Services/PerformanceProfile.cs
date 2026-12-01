using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;

namespace Gameoteca.Services
{
    /// <summary>Preferência do usuário: Auto = o app decide pelo hardware.</summary>
    public enum PerformanceMode { Auto, Economy, Full }

    /// <summary>
    /// Ponto único que decide "este PC é forte ou fraco?" e adapta o app.
    /// A MESMA instalação roda nos dois tipos de PC: no forte tudo fica como sempre foi;
    /// no fraco, desligamos o que é caro (sombras), reduzimos a frequência dos timers e
    /// devolvemos memória ao Windows quando você abre um jogo.
    /// </summary>
    public static class PerformanceProfile
    {
        // ---- Limites usados na detecção automática ----
        // Menos de 3 GB de RAM: um PC de 2 GB reporta ~1,5 a 2 GB utilizáveis (o resto vai para o vídeo
        // integrado). Um PC de 4 GB reporta ~3,3 a 3,9 GB, então fica de fora (não é "fraco" por RAM).
        private const ulong LowRamLimitBytes = 3UL * 1024 * 1024 * 1024;

        // 2 núcleos ou menos (Celerons/Pentiums dual-core antigos) = pouca folga para renderização + jogo.
        private const int LowCpuCoreLimit = 2;

        // Nomes dos efeitos declarados no App.xaml que podem ser desligados no modo econômico.
        private static readonly string[] EffectKeys = { "CardShadowEffect", "FocusGlowEffect" };

        // Guardamos o efeito original de cada chave para poder RESTAURAR ao sair do modo econômico.
        private static readonly Dictionary<string, object?> OriginalEffects = new();

        private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

        // Mesma pasta usada pelo library.json (%AppData%\Gameoteca).
        private static readonly string SettingsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Gameoteca", "performance.json");

        /// <summary>O que está salvo (Auto na primeira execução).</summary>
        public static PerformanceMode Mode { get; private set; } = PerformanceMode.Auto;

        /// <summary>Resultado efetivo: true = modo econômico ligado agora.</summary>
        public static bool IsEconomy { get; private set; }

        // ---- Parâmetros que dependem do modo (lidos "na hora", então a troca vale sem reiniciar) ----

        /// <summary>Intervalo de leitura do controle com a Gameoteca em foco. 33ms ≈ 30 leituras/s (suficiente p/ menus).</summary>
        public static int ActivePollMs => IsEconomy ? 33 : 20;

        /// <summary>Intervalo de leitura do controle com a Gameoteca em segundo plano (você está jogando).</summary>
        public static int IdlePollMs => IsEconomy ? 300 : 150;

        /// <summary>De quanto em quanto tempo procurar um controle novo quando não há nenhum.</summary>
        public static int ReconnectCheckMs => IsEconomy ? 4000 : 2000;

        /// <summary>
        /// Largura (px) em que as capas são decodificadas. O card tem 160px de largura:
        /// 160 = 1 pixel de imagem por pixel de tela (PC fraco); 320 = nítido em telas de alta densidade (PC forte).
        /// </summary>
        public static int CoverDecodeWidth => IsEconomy ? 160 : 320;

        // ------------------------------------------------------------------

        /// <summary>
        /// Chamar UMA vez no início (App.OnStartup), antes de criar qualquer janela:
        /// carrega a preferência, detecta o hardware e aplica o visual.
        /// </summary>
        public static void Initialize()
        {
            Mode = LoadMode();
            CaptureOriginalEffects();

            IsEconomy = Mode switch
            {
                PerformanceMode.Economy => true,
                PerformanceMode.Full => false,
                _ => DetectWeakHardware()
            };

            ApplyVisuals();
        }

        /// <summary>
        /// Chamado quando o usuário marca/desmarca "Modo econômico".
        /// A escolha explícita passa a valer sobre a detecção automática e fica salva.
        /// </summary>
        public static void SetEconomy(bool economy)
        {
            Mode = economy ? PerformanceMode.Economy : PerformanceMode.Full;
            IsEconomy = economy;
            SaveMode();
            ApplyVisuals();
        }

        // ------------------------------------------------------------------
        // Detecção de hardware
        // ------------------------------------------------------------------
        private static bool DetectWeakHardware()
        {
            ulong totalRam = GetTotalPhysicalMemory();
            bool lowRam = totalRam > 0 && totalRam < LowRamLimitBytes;
            bool lowCpu = Environment.ProcessorCount <= LowCpuCoreLimit;

            // RenderCapability.Tier: 0 = sem aceleração de vídeo (WPF desenha tudo pela CPU),
            // 1 = parcial, 2 = total. Tier 0 acontece em GPUs muito antigas, drivers ausentes e máquinas virtuais.
            bool noGpuAcceleration = false;
            try { noGpuAcceleration = (RenderCapability.Tier >> 16) == 0; }
            catch { /* se não der para consultar, assumimos que há aceleração */ }

            Debug.WriteLine($"[Performance] RAM={totalRam / (1024 * 1024)}MB, núcleos={Environment.ProcessorCount}, " +
                            $"semGPU={noGpuAcceleration} => econômico={lowRam || lowCpu || noGpuAcceleration}");

            return lowRam || lowCpu || noGpuAcceleration;
        }

        // ------------------------------------------------------------------
        // Visual: liga/desliga as sombras declaradas em App.xaml
        // ------------------------------------------------------------------
        // Como funciona: no XAML os controles usam {DynamicResource CardShadowEffect} (e FocusGlowEffect).
        // DynamicResource "acompanha" o dicionário: se trocarmos o valor da chave, todos os controles
        // se atualizam sozinhos. Valor null = sem efeito. Assim o modo muda NA HORA, sem reabrir o app.
        // Sombra (DropShadowEffect) é um pixel shader por elemento: bonita, mas cara quando a GPU
        // é fraca ou ausente, e a lista de jogos tem um por card.
        private static void CaptureOriginalEffects()
        {
            var resources = Application.Current?.Resources;
            if (resources == null) return;

            foreach (var key in EffectKeys)
            {
                if (!OriginalEffects.ContainsKey(key) && resources.Contains(key))
                    OriginalEffects[key] = resources[key];
            }
        }

        private static void ApplyVisuals()
        {
            var resources = Application.Current?.Resources;
            if (resources == null) return;

            foreach (var key in EffectKeys)
            {
                if (!OriginalEffects.TryGetValue(key, out var original)) continue;

                object? value = IsEconomy ? null : original;
                try
                {
                    resources[key] = value;
                }
                catch (Exception ex)
                {
                    // Plano B: se o dicionário não aceitar null, remover a chave também resulta em "sem efeito".
                    Debug.WriteLine($"[Performance] Não foi possível trocar '{key}': {ex.Message}");
                    if (value == null) resources.Remove(key);
                }
            }
        }

        // ------------------------------------------------------------------
        // Preferência salva em disco
        // ------------------------------------------------------------------
        private sealed class SettingsFile
        {
            [JsonConverter(typeof(JsonStringEnumConverter))]
            public PerformanceMode Mode { get; set; } = PerformanceMode.Auto;
        }

        private static PerformanceMode LoadMode()
        {
            try
            {
                if (!File.Exists(SettingsPath)) return PerformanceMode.Auto;
                var json = File.ReadAllText(SettingsPath);
                return JsonSerializer.Deserialize<SettingsFile>(json)?.Mode ?? PerformanceMode.Auto;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Performance] Falha ao ler preferência: {ex.Message}");
                return PerformanceMode.Auto;
            }
        }

        private static void SaveMode()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
                File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new SettingsFile { Mode = Mode }, JsonOpts));
            }
            catch (Exception ex)
            {
                // Não salvar a preferência não é grave: só volta a valer a detecção automática na próxima vez.
                Debug.WriteLine($"[Performance] Falha ao salvar preferência: {ex.Message}");
            }
        }

        // ------------------------------------------------------------------
        // Memória
        // ------------------------------------------------------------------
        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr minimumWorkingSetSize, IntPtr maximumWorkingSetSize);

        private static ulong GetTotalPhysicalMemory()
        {
            try
            {
                var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
                return GlobalMemoryStatusEx(ref status) ? status.ullTotalPhys : 0;
            }
            catch
            {
                return 0; // 0 = "não sei": a checagem de RAM é ignorada, as outras continuam valendo
            }
        }

        /// <summary>
        /// Devolve memória. Sempre faz a coleta de lixo (como o app já fazia). No modo econômico,
        /// também pede ao Windows para tirar da RAM as páginas que o app não está usando
        /// (o "working set"). Isso é o que realmente importa em PC de 2 GB: quando você abre um jogo,
        /// a memória que a Gameoteca ocupa passa a ficar disponível para ele em vez de forçar o Windows
        /// a usar o disco (swap), que é lento e causa travadas no jogo.
        /// As páginas voltam sozinhas, sob demanda, quando você retorna à Gameoteca.
        /// </summary>
        public static void TrimMemory()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            if (!IsEconomy) return;

            try
            {
                // (-1, -1) é o valor especial documentado pelo Windows para "esvazie o working set".
                SetProcessWorkingSetSize(GetCurrentProcess(), (IntPtr)(-1), (IntPtr)(-1));
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Performance] Falha ao reduzir working set: {ex.Message}");
            }
        }
    }
}

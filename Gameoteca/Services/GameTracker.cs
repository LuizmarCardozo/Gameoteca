using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Gameoteca.Services
{
    /// <summary>
    /// Acompanha um jogo que a Gameoteca acabou de abrir: avisa quando ele ABRIU (apareceu uma janela) e
    /// quando FECHOU (inclusive se fechou por erro/travamento). É isso que permite esconder a Gameoteca
    /// enquanto você joga e trazê-la de volta sozinha quando o jogo terminar.
    ///
    /// Só existe acompanhamento para os casos em que dá para ter CERTEZA de qual é o jogo:
    ///  - programas abertos direto (.exe, emulador, atalho .lnk): rastreados com um Job Object;
    ///  - jogos da Steam (steam://): rastreados pelo registro da própria Steam.
    /// Epic, Battle.net e outros launchers NÃO são acompanhados (não há como saber qual processo é o jogo):
    /// nesses casos Create devolve null e a Gameoteca simplesmente continua visível, como sempre foi.
    /// </summary>
    public abstract class GameTracker : IDisposable
    {
        /// <summary>Espera o jogo abrir. true = abriu; false = não abriu (acabou o tempo ou ele já encerrou).</summary>
        public abstract Task<bool> WaitForOpenAsync(TimeSpan timeout, CancellationToken ct);

        /// <summary>Espera o jogo fechar (por qualquer motivo).</summary>
        public abstract Task WaitForExitAsync(CancellationToken ct);

        public virtual void Dispose() { }

        /// <summary>Escolhe como acompanhar o jogo. Devolve null quando não dá para acompanhar com segurança.</summary>
        public static GameTracker? Create(Process? process, string? steamUri)
        {
            // Jogo da Steam: ignoramos o "process" de propósito. Abrir um link steam:// só faz o Windows
            // chamar steam.exe, que repassa o pedido ao cliente já aberto e termina na hora; esse processo
            // NÃO é o jogo, e acompanhá-lo daria a impressão de que o jogo "fechou" um segundo depois.
            if (!string.IsNullOrEmpty(steamUri))
                return SteamTracker.TryCreate();

            return process != null ? ProcessJobTracker.TryCreate(process) : null;
        }
    }

    // ----------------------------------------------------------------------
    // Jogos da Steam
    // ----------------------------------------------------------------------
    internal sealed class SteamTracker : GameTracker
    {
        // A Steam grava no registro o AppID do jogo em execução (e 0 quando nenhum está rodando).
        private static int ReadRunningAppId()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
                return key?.GetValue("RunningAppID") is int id ? id : 0;
            }
            catch
            {
                return 0;
            }
        }

        public static SteamTracker? TryCreate()
        {
            // Se JÁ há outro jogo da Steam rodando, não temos como saber qual é o "nosso": não acompanhamos.
            return ReadRunningAppId() == 0 ? new SteamTracker() : null;
        }

        public override async Task<bool> WaitForOpenAsync(TimeSpan timeout, CancellationToken ct)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                if (ReadRunningAppId() != 0) return true;

                // ConfigureAwait(false): a espera continua em segundo plano, sem ocupar a thread da interface.
                await Task.Delay(1000, ct).ConfigureAwait(false);
            }
            return false;
        }

        public override async Task WaitForExitAsync(CancellationToken ct)
        {
            // Exige 3 leituras seguidas com "nenhum jogo" (~6s) antes de concluir que fechou. A Steam pode
            // zerar o valor por um instante ao trocar de tela/atualizar, e isso não significa que o jogo fechou.
            int consecutiveZero = 0;
            while (consecutiveZero < 3)
            {
                await Task.Delay(2000, ct).ConfigureAwait(false);
                consecutiveZero = ReadRunningAppId() == 0 ? consecutiveZero + 1 : 0;
            }
        }
    }

    // ----------------------------------------------------------------------
    // Programas abertos direto (.exe, emulador, atalho .lnk)
    // ----------------------------------------------------------------------
    internal sealed class ProcessJobTracker : GameTracker
    {
        // Programas que são "plataformas" (ficam abertas por horas) ou intermediários: acompanhá-los esconderia
        // a Gameoteca até você fechar a plataforma inteira, e não o jogo. Para esses, não acompanhamos.
        private static readonly HashSet<string> NotTrackable = new(StringComparer.OrdinalIgnoreCase)
        {
            "steam", "steamwebhelper", "epicgameslauncher", "battle.net", "eadesktop", "origin",
            "galaxyclient", "upc", "ubisoftconnect", "riotclientservices",
            "explorer", "cmd", "powershell", "pwsh", "wscript", "cscript"
        };

        // Se NENHUMA janela do jogo existir por tanto tempo, consideramos que ele acabou, mesmo que sobrem
        // processos de fundo (serviços anti-cheat, atualizadores...). Sem isso, um processo esquecido em segundo
        // plano impediria a Gameoteca de voltar. 10s evita falso alarme na troca launcher -> jogo.
        private static readonly TimeSpan NoWindowGrace = TimeSpan.FromSeconds(10);

        private const int MaxTrackedProcesses = 256;

        private readonly Process _process;
        private IntPtr _job;

        public static ProcessJobTracker? TryCreate(Process process)
        {
            try
            {
                // Já terminou (ex.: um "starter" que só abre o jogo de verdade e sai): não dá para acompanhar.
                if (process.HasExited) return null;
                if (NotTrackable.Contains(process.ProcessName)) return null;

                return new ProcessJobTracker(process);
            }
            catch
            {
                // Acesso negado (programa que pede administrador), processo sumiu no meio etc.:
                // na dúvida, não acompanhamos e a Gameoteca continua visível.
                return null;
            }
        }

        private ProcessJobTracker(Process process)
        {
            _process = process;

            // JOB OBJECT: um "grupo" de processos do Windows. Todo processo que o programa abrir DEPOIS de
            // entrar no grupo (os filhos, netos...) entra junto automaticamente. Assim acompanhamos o jogo
            // mesmo quando o .exe que abrimos é só um launcher que inicia o jogo de verdade e se fecha.
            // Nenhum limite é definido, então fechar o grupo NÃO derruba o jogo.
            _job = CreateJobObject(IntPtr.Zero, null);
            if (_job != IntPtr.Zero && !AssignProcessToJobObject(_job, process.Handle))
            {
                // Não foi possível agrupar (ex.: o processo já pertence a outro grupo que não permite).
                // Seguimos acompanhando apenas o processo principal, que cobre a maioria dos jogos.
                CloseHandle(_job);
                _job = IntPtr.Zero;
            }
        }

        public override async Task<bool> WaitForOpenAsync(TimeSpan timeout, CancellationToken ct)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();

                var ids = GetProcessIds();
                if (ids != null)
                {
                    // Tudo encerrou sem nunca mostrar uma janela: o jogo não abriu (erro ao iniciar).
                    if (ids.Count == 0) return false;
                    if (HasVisibleWindow(ids)) return true;
                }

                await Task.Delay(500, ct).ConfigureAwait(false);
            }
            return false;
        }

        public override async Task WaitForExitAsync(CancellationToken ct)
        {
            var lastWindowSeen = DateTime.UtcNow;
            while (true)
            {
                await Task.Delay(1500, ct).ConfigureAwait(false);

                var ids = GetProcessIds();
                if (ids == null) continue;          // não deu para consultar agora: tenta de novo, sem concluir nada
                if (ids.Count == 0) return;         // todos os processos do jogo encerraram

                if (HasVisibleWindow(ids)) lastWindowSeen = DateTime.UtcNow;
                else if (DateTime.UtcNow - lastWindowSeen > NoWindowGrace) return;
            }
        }

        public override void Dispose()
        {
            if (_job != IntPtr.Zero)
            {
                CloseHandle(_job);
                _job = IntPtr.Zero;
            }
            _process.Dispose();
        }

        // IDs de todos os processos vivos do grupo. Devolve null se não conseguiu consultar
        // (o chamador NÃO deve tratar isso como "o jogo fechou").
        private HashSet<int>? GetProcessIds()
        {
            var ids = new HashSet<int>();

            // Sem grupo: acompanhamos só o processo principal.
            if (_job == IntPtr.Zero)
            {
                try { if (!_process.HasExited) ids.Add(_process.Id); }
                catch { return null; }
                return ids;
            }

            // Layout da estrutura do Windows (JOBOBJECT_BASIC_PROCESS_ID_LIST):
            //   [0..3]  NumberOfAssignedProcesses
            //   [4..7]  NumberOfProcessIdsInList
            //   [8..]   lista de IDs (cada um do tamanho de um ponteiro: 4 bytes em 32 bits, 8 em 64 bits)
            int bufferSize = 8 + IntPtr.Size * MaxTrackedProcesses;
            IntPtr buffer = Marshal.AllocHGlobal(bufferSize);
            try
            {
                if (!QueryInformationJobObject(_job, JobObjectBasicProcessIdList, buffer, (uint)bufferSize, IntPtr.Zero))
                    return null;

                int listed = Marshal.ReadInt32(buffer, 4);
                for (int i = 0; i < listed && i < MaxTrackedProcesses; i++)
                {
                    long pid = IntPtr.Size == 8
                        ? Marshal.ReadInt64(buffer, 8 + i * 8)
                        : Marshal.ReadInt32(buffer, 8 + i * 4);
                    ids.Add((int)pid);
                }
                return ids;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        // Existe alguma janela "de verdade" (visível, de tamanho razoável) pertencendo a esses processos?
        // Isso é o que significa "o jogo abriu". Descarta janelas invisíveis/minúsculas que quase todo programa
        // cria só para uso interno.
        private static bool HasVisibleWindow(HashSet<int> processIds)
        {
            bool found = false;

            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd)) return true;

                GetWindowThreadProcessId(hwnd, out uint pid);
                if (!processIds.Contains((int)pid)) return true;

                // Minimizada (alt+tab) continua sendo a janela do jogo: ele está aberto.
                if (IsIconic(hwnd)) { found = true; return false; }

                // Janelas "de ferramenta" (balões, tooltips) não contam.
                if ((GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) != 0) return true;

                if (GetWindowRect(hwnd, out RECT rect) &&
                    rect.Right - rect.Left >= 200 && rect.Bottom - rect.Top >= 150)
                {
                    found = true;
                    return false; // achou: para a enumeração
                }
                return true; // continua procurando
            }, IntPtr.Zero);

            return found;
        }

        // ---------------- Interop com o Windows ----------------
        private const int JobObjectBasicProcessIdList = 3;
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOOLWINDOW = 0x00000080;

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left, Top, Right, Bottom;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObject(IntPtr jobAttributes, string? name);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint infoLength, IntPtr returnLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        private static extern int GetWindowLong(IntPtr hWnd, int index);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    }
}

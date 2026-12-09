using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gameoteca.Models;
using Gameoteca.Services;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Runtime.InteropServices;

namespace Gameoteca.ViewModels
{
    // SIMULADOR DE TECLADO
    public static class KeyboardSimulator
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        public const byte VK_LEFT = 0x25;
        public const byte VK_UP = 0x26;
        public const byte VK_RIGHT = 0x27;
        public const byte VK_DOWN = 0x28;
        public const byte VK_RETURN = 0x0D;
        public const byte VK_ESCAPE = 0x1B;

        public static void PressKey(byte keyCode)
        {
            // ÚLTIMA LINHA DE DEFESA: keybd_event injeta a tecla no Windows INTEIRO, na janela que estiver
            // em foco. Se a Gameoteca não estiver em primeiro plano (ex.: você está num jogo), a tecla
            // iria parar dentro do jogo. Os handlers do controle já filtram isso, mas deixar a trava
            // aqui garante que NENHUM caminho de código consiga vazar teclas para fora do app.
            if (!JoystickService.IsAppInForeground) return;

            keybd_event(keyCode, 0, 0, UIntPtr.Zero);
            keybd_event(keyCode, 0, 2, UIntPtr.Zero);
        }
    }

    public partial class MainViewModel : ObservableObject
    {
        private readonly LibraryStorage _storage = new();
        private readonly LaunchService _launcher = new();
        private readonly DialogService _dialogs = new();
        private readonly ScanService _scanner = new();
        private readonly JoystickService _joystickService;

        public ObservableCollection<Emulator> Emulators { get; } = new();
        public ObservableCollection<GameItem> Games { get; } = new();
        public ObservableCollection<FolderMapping> Mappings { get; } = new();

        public ObservableCollection<string> AvailableExtensions { get; } = new()
        {
            ".zip", ".7z", ".iso", ".bin", ".cue", ".smc", ".sfc", ".n64", ".z64", ".gba", ".nds", ".exe", ".lnk", ".url"
        };

        [ObservableProperty] private GameItem? _selectedGame;
        [ObservableProperty] private Emulator? _selectedEmulator;
        [ObservableProperty] private FolderMapping? _selectedMapping;
        [ObservableProperty] private int _selectedTabIndex;

        // Propriedade para inicialização com o Windows
        [ObservableProperty] private bool _runOnStartup;

        // Modo econômico (sombras desligadas, menos CPU/RAM). Já nasce ligado sozinho em PCs fracos;
        // o usuário pode trocar quando quiser e a escolha fica salva.
        [ObservableProperty] private bool _economyMode;

        partial void OnEconomyModeChanged(bool value)
        {
            PerformanceProfile.SetEconomy(value);
        }

        public static bool IsContextMenuOpen { get; set; } = false;

        public event EventHandler? OpenContextMenuRequested;
        public ControllerConfig ControllerSettings { get; set; } = ControllerConfig.Load();

        private const int GridColumns = 5;
        private bool _isAxisXActive;
        private bool _isAxisYActive;

        public MainViewModel(JoystickService joystickService)
        {
            _joystickService = joystickService;

            // Atribui o CAMPO (e não a propriedade) para refletir o estado atual sem disparar
            // OnEconomyModeChanged, que regravaria a preferência à toa.
            _economyMode = PerformanceProfile.IsEconomy;

            _joystickService.ButtonPressed += OnJoystickButtonPressed;
            _joystickService.AxisChanged += OnJoystickAxisChanged;
            _joystickService.DPadChanged += OnDPadChanged;

            Emulators.CollectionChanged += (s, e) => OnPropertyChanged(nameof(AvailablePlatforms));

            CheckStartupState();
            InitTask = InitAsync();
        }

        /// <summary>
        /// Termina quando a biblioteca acabou de carregar. O App usa isso para mostrar avisos de
        /// recuperação DEPOIS de a janela aparecer (e não por cima da splash).
        /// </summary>
        public Task InitTask { get; }

        /// <summary>Aviso a exibir ao usuário se a biblioteca precisou ser recuperada de um backup.</summary>
        public string? StartupWarning { get; private set; }

        public void ShowStartupWarningIfAny()
        {
            if (StartupWarning == null) return;
            _dialogs.ShowError(StartupWarning, "Biblioteca");
            StartupWarning = null;
        }

        private void CheckStartupState()
        {
            try
            {
                // Aberta com permissão de escrita porque, se o registro estiver no formato antigo,
                // atualizamos logo abaixo.
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", true);
                if (key != null)
                {
                    var current = key.GetValue("Gameoteca") as string;
                    _runOnStartup = current != null;

                    // Migração: quem ativou antes desta versão tem só o caminho do programa registrado.
                    // Acrescentamos o argumento "--startup" (o aviso "fui aberto pelo Windows"), que faz o app
                    // pular a splash e abrir mais rápido. Só mexemos se for o MESMO programa em execução,
                    // para não "sequestrar" a entrada de outra cópia do app.
                    if (current != null && Environment.ProcessPath is { } exe)
                    {
                        var legacy = $"\"{exe}\"";
                        if (string.Equals(current.Trim(), legacy, StringComparison.OrdinalIgnoreCase))
                            key.SetValue("Gameoteca", $"{legacy} {App.StartupArgument}");
                    }
                }
            }
            catch { }
        }

        partial void OnRunOnStartupChanged(bool value)
        {
            SetStartup(value);
        }

        private void SetStartup(bool enable)
        {
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", true);
                if (key != null)
                {
                    if (enable)
                    {
                        string? path = Environment.ProcessPath;
                        // "--startup" avisa o app de que foi o Windows que o abriu (ele então pula a splash).
                        if (path != null) key.SetValue("Gameoteca", $"\"{path}\" {App.StartupArgument}");
                    }
                    else
                    {
                        key.DeleteValue("Gameoteca", false);
                    }
                }
            }
            catch (Exception ex)
            {
                _dialogs.ShowError($"Erro ao configurar inicialização: {ex.Message}", "Erro");
            }
        }

        private async Task InitAsync()
        {
            // Este método é chamado com `_ = InitAsync()` (disparar e esquecer). Sem try/catch, uma
            // exceção aqui ficaria "engolida" numa Task ignorada: o app abriria com a biblioteca vazia
            // e sem nenhuma explicação. Por isso tratamos e mostramos o erro.
            try
            {
                var state = await _storage.LoadAsync();
                Emulators.Clear(); foreach (var e in state.Emulators) Emulators.Add(e);
                Games.Clear(); foreach (var g in state.Games) Games.Add(g);
                Mappings.Clear();

                foreach (var m in state.Mappings)
                {
                    m.PropertyChanged += Mapping_PropertyChanged;
                    Mappings.Add(m);
                }

                // ✅ OTIMIZAÇÃO: Limpa a RAM após carregar tudo, mas SEM pressa (ver TrimMemoryLaterAsync).
                _ = TrimMemoryLaterAsync();

                // Se o arquivo estava danificado, o LibraryStorage já se recuperou (backup/vazio).
                // Só guardamos o aviso: quem decide quando mostrá-lo é o App, depois que a janela aparecer.
                StartupWarning = _storage.LoadWarning;
            }
            catch (Exception ex)
            {
                _dialogs.ShowError($"Erro ao carregar a biblioteca:\n{ex.Message}", "Erro");
            }
        }

        // Limpeza de memória ADIADA: a coleta de lixo forçada trava a interface por um instante, e fazê-la
        // bem na abertura (quando o Windows ainda está ocupado ligando) só deixava tudo mais lento.
        // Esperamos 8s e rodamos em segundo plano (Task.Run), já com a janela pronta e o usuário no controle.
        private static async Task TrimMemoryLaterAsync()
        {
            await Task.Delay(8000);
            await Task.Run(PerformanceProfile.TrimMemory);
        }

        // ✅ MÉTODO DE OTIMIZAÇÃO DE MEMÓRIA
        // Centralizado no PerformanceProfile: faz a mesma coleta de lixo de sempre e, no Modo econômico,
        // também devolve ao Windows a memória que o app não está usando (importante em PCs de 2 GB).
        private void ReduceMemoryUsage()
        {
            PerformanceProfile.TrimMemory();
        }

        public IEnumerable<PlatformOption> AvailablePlatforms
        {
            get
            {
                yield return new PlatformOption { Id = null, Name = "PC" };
                foreach (var emu in Emulators)
                {
                    yield return new PlatformOption { Id = emu.Id, Name = emu.Name };
                }
            }
        }

        [RelayCommand]
        private void OpenControllerMapping()
        {
            _joystickService.ButtonPressed -= OnJoystickButtonPressed;
            _joystickService.AxisChanged -= OnJoystickAxisChanged;
            _joystickService.DPadChanged -= OnDPadChanged;

            var mapWindow = new Views.ControllerMappingWindow(_joystickService, ControllerSettings);
            if (mapWindow.ShowDialog() == true)
            {
                ControllerSettings = ControllerConfig.Load();
            }

            // ✅ OTIMIZAÇÃO: Limpa rastros de memória da janela recém-fechada
            ReduceMemoryUsage();

            _joystickService.ButtonPressed += OnJoystickButtonPressed;
            _joystickService.AxisChanged += OnJoystickAxisChanged;
            _joystickService.DPadChanged += OnDPadChanged;
        }

        private void OnJoystickButtonPressed(object? sender, int button)
        {
            // Se você está num jogo/emulador, os botões do controle pertencem a ele.
            // Sem esta checagem, apertar "A" no jogo também mandava Enter (e "B" mandava Esc)
            // para dentro do jogo, e o botão de "Adicionar" abria a janela da Gameoteca por cima.
            if (!JoystickService.IsAppInForeground) return;

            Application.Current.Dispatcher.Invoke(() =>
            {
                if (button == ControllerSettings.ButtonPlay)
                {
                    KeyboardSimulator.PressKey(KeyboardSimulator.VK_RETURN);
                }
                else if (button == ControllerSettings.ButtonBack)
                {
                    KeyboardSimulator.PressKey(KeyboardSimulator.VK_ESCAPE);
                }
                else if (button == ControllerSettings.ButtonAdd)
                {
                    if (AddGameCommand.CanExecute(null)) AddGameCommand.Execute(null);
                }
                else if (button == ControllerSettings.ButtonOptions)
                {
                    OpenContextMenuRequested?.Invoke(this, EventArgs.Empty);
                }
            });
        }

        private void OnDPadChanged(object? sender, DPadDirection direction)
        {
            // Mesmo motivo do botão: o D-Pad do jogo não pode virar setas do teclado fora da Gameoteca.
            if (!JoystickService.IsAppInForeground) return;

            Application.Current.Dispatcher.Invoke(() =>
            {
                if (direction == DPadDirection.Up) KeyboardSimulator.PressKey(KeyboardSimulator.VK_UP);
                else if (direction == DPadDirection.Down) KeyboardSimulator.PressKey(KeyboardSimulator.VK_DOWN);
                else if (direction == DPadDirection.Left) KeyboardSimulator.PressKey(KeyboardSimulator.VK_LEFT);
                else if (direction == DPadDirection.Right) KeyboardSimulator.PressKey(KeyboardSimulator.VK_RIGHT);
            });
        }

        private void OnJoystickAxisChanged(object? sender, JoystickAxisEventArgs e)
        {
            const int deadZone = 15000;

            // Fora de primeiro plano ignoramos o analógico. Também zeramos as "travas" de eixo:
            // se você soltar o analógico enquanto joga, a trava ficaria presa em "ativo" e o primeiro
            // movimento ao voltar para a Gameoteca seria ignorado.
            if (!JoystickService.IsAppInForeground)
            {
                _isAxisXActive = false;
                _isAxisYActive = false;
                return;
            }

            Application.Current.Dispatcher.Invoke(() =>
            {
                if (e.Axis == AxisType.X)
                {
                    if (e.Value < -deadZone && !_isAxisXActive)
                    {
                        _isAxisXActive = true;
                        KeyboardSimulator.PressKey(KeyboardSimulator.VK_LEFT);
                    }
                    else if (e.Value > deadZone && !_isAxisXActive)
                    {
                        _isAxisXActive = true;
                        KeyboardSimulator.PressKey(KeyboardSimulator.VK_RIGHT);
                    }
                    else if (e.Value > -deadZone && e.Value < deadZone)
                    {
                        _isAxisXActive = false;
                    }
                }
                else if (e.Axis == AxisType.Y)
                {
                    if (e.Value < -deadZone && !_isAxisYActive)
                    {
                        _isAxisYActive = true;
                        KeyboardSimulator.PressKey(KeyboardSimulator.VK_UP);
                    }
                    else if (e.Value > deadZone && !_isAxisYActive)
                    {
                        _isAxisYActive = true;
                        KeyboardSimulator.PressKey(KeyboardSimulator.VK_DOWN);
                    }
                    else if (e.Value > -deadZone && e.Value < deadZone)
                    {
                        _isAxisYActive = false;
                    }
                }
            });
        }

        private void Mapping_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(FolderMapping.EmulatorId))
            {
                if (sender is FolderMapping map)
                {
                    if (map.EmulatorId == null)
                    {
                        map.Plataform = "PC";
                        map.ExtensionsText = ".exe; .lnk; .url";
                    }
                    else
                    {
                        var emu = Emulators.FirstOrDefault(x => x.Id == map.EmulatorId);
                        map.Plataform = emu?.Name ?? "Desconhecido";
                    }
                    _ = PersistAsync();
                }
            }
        }

        // Evita encher a tela de janelas de erro se o disco estiver cheio e vários salvamentos falharem seguidos.
        private bool _saveErrorShown;

        private async Task PersistAsync()
        {
            // Vários chamadores usam `_ = PersistAsync()` (sem await). Se a exceção escapasse daqui,
            // ela sumiria silenciosamente e você acharia que salvou. Capturamos e avisamos uma vez.
            try
            {
                await _storage.SaveAsync(new LibraryState
                {
                    // ToList() tira uma "foto" das coleções no momento da chamada (thread da UI).
                    Games = Games.ToList(),
                    Emulators = Emulators.ToList(),
                    Mappings = Mappings.ToList()
                });
                _saveErrorShown = false; // voltou a funcionar: o próximo erro pode avisar de novo
            }
            catch (Exception ex)
            {
                if (_saveErrorShown) return;
                _saveErrorShown = true;
                _dialogs.ShowError($"Não foi possível salvar a biblioteca:\n{ex.Message}", "Erro ao salvar");
            }
        }

        [RelayCommand]
        private async Task ClearGameEmulator(GameItem? item)
        {
            var target = item ?? SelectedGame;
            if (target == null) return;
            target.EmulatorId = null;
            target.Plataform = "PC";
            await PersistAsync();
        }

        [RelayCommand]
        private async Task AddCustomExtension(FolderMapping map)
        {
            if (map == null) return;
            var newExt = _dialogs.AskForText("Outra Extensão", "Digite o formato:");
            if (!string.IsNullOrWhiteSpace(newExt))
            {
                if (!newExt.StartsWith(".")) newExt = "." + newExt;
                map.ExtensionsText = string.IsNullOrWhiteSpace(map.ExtensionsText) ? newExt : map.ExtensionsText + "; " + newExt;
                await PersistAsync();
            }
        }

        [RelayCommand]
        private async Task RemoveGame(GameItem? item)
        {
            var t = item ?? SelectedGame;
            if (t != null)
            {
                Games.Remove(t);
                // Apaga a capa que o app baixou para este jogo (não mexe em imagens que VOCÊ escolheu do PC).
                CoverSearchService.DeleteCoverFiles(t.Id);
            }
            await PersistAsync();
        }

        [RelayCommand]
        private async Task RemoveEmulator(Emulator? item)
        {
            var t = item ?? SelectedEmulator;
            if (t != null) Emulators.Remove(t);
            await PersistAsync();
        }

        [RelayCommand]
        private async Task RemoveMapping(FolderMapping? item)
        {
            var t = item ?? SelectedMapping;
            if (t != null)
            {
                t.PropertyChanged -= Mapping_PropertyChanged;
                Mappings.Remove(t);
            }
            await PersistAsync();
        }

        [RelayCommand]
        private async Task RenameGame(GameItem? item)
        {
            var target = item ?? SelectedGame;
            if (target == null) return;
            var current = target.Title ?? "";
            var newName = _dialogs.AskForText("Renomear Jogo", current);
            if (string.IsNullOrWhiteSpace(newName)) return;
            newName = newName.Trim();
            if (newName == current) return;
            target.Title = newName;
            await PersistAsync();
        }

        [RelayCommand]
        private async Task RenameEmulator(Emulator? item)
        {
            var target = item ?? SelectedEmulator;
            if (target == null) return;
            var current = target.Name ?? "";
            var newName = _dialogs.AskForText("Renomear Emulador", current);
            if (string.IsNullOrWhiteSpace(newName)) return;
            newName = newName.Trim();
            if (newName == current) return;
            target.Name = newName;
            foreach (var g in Games.Where(g => g.EmulatorId == target.Id)) g.Plataform = newName;
            foreach (var m in Mappings.Where(m => m.EmulatorId == target.Id)) m.Plataform = newName;
            await PersistAsync();
        }

        // ---------- Sessão de jogo (Modo econômico) ----------
        // No Modo econômico, ao abrir um jogo a Gameoteca mostra "carregando", se esconde na bandeja quando o jogo
        // abre e volta sozinha quando ele fecha. Isso libera CPU e memória para o jogo, o que importa muito em PC fraco.
        [ObservableProperty] private bool _isLaunching;
        [ObservableProperty] private string _launchingMessage = "";

        /// <summary>O jogo abriu: a janela deve se esconder na bandeja. O texto é o título do jogo.</summary>
        public event EventHandler<string>? GameSessionStarted;

        /// <summary>O jogo fechou (inclusive por erro): a janela deve voltar.</summary>
        public event EventHandler? GameSessionEnded;

        // Existe enquanto há um jogo abrindo OU em execução sob o controle da Gameoteca.
        // Serve também de trava para não abrir dois jogos ao mesmo tempo.
        private CancellationTokenSource? _sessionCts;

        [RelayCommand]
        private void CancelLaunch() => EndSessionTracking();

        /// <summary>
        /// Para de acompanhar o jogo atual (sem fechá-lo). Usado quando o usuário cancela o "carregando" ou
        /// reabre a Gameoteca manualmente pela bandeja: ele assumiu o controle, não há mais nada a restaurar sozinho.
        /// </summary>
        public void EndSessionTracking() => _sessionCts?.Cancel();

        [RelayCommand]
        private void PlaySelected(GameItem? item)
        {
            var target = item ?? SelectedGame;
            if (target == null) return;

            // Já há um jogo abrindo/em execução acompanhado pela Gameoteca: ignora, para não abrir outro por cima.
            if (_sessionCts != null) return;

            var (process, steamUri) = StartGame(target);

            // Fora do Modo econômico nada muda: abre o jogo e a Gameoteca continua visível, como sempre foi.
            if (PerformanceProfile.IsEconomy)
                _ = RunGameSessionAsync(target, process, steamUri);
        }

        private (Process? Process, string? SteamUri) StartGame(GameItem target)
        {
            if (IsShortcutLike(target)) return TryLaunchShortcut(target);

            if (target.EmulatorId != null)
            {
                var emu = Emulators.FirstOrDefault(e => e.Id == target.EmulatorId);
                if (emu != null) return (_launcher.Launch(emu, target), null);
            }
            return (_launcher.LaunchGameOnly(target), null);
        }

        private async Task RunGameSessionAsync(GameItem game, Process? process, string? steamUri)
        {
            // A trava é criada ANTES de qualquer espera, para um segundo clique rápido não passar por ela.
            var cts = new CancellationTokenSource();
            _sessionCts = cts;
            GameTracker? tracker = null;

            try
            {
                // Montar o acompanhamento chama o Windows; fazemos em segundo plano para não prender a tela.
                tracker = await Task.Run(() => GameTracker.Create(process, steamUri));

                // Não dá para acompanhar este jogo com segurança (ex.: Epic/Battle.net): a Gameoteca fica
                // visível como sempre, em vez de arriscar sumir e não saber quando voltar.
                if (tracker == null) return;

                LaunchingMessage = $"Abrindo {game.Title}...";
                IsLaunching = true;

                // Jogos da Steam podem demorar bem mais: a Steam às vezes precisa atualizar/iniciar antes.
                var timeout = steamUri != null ? TimeSpan.FromSeconds(120) : TimeSpan.FromSeconds(45);
                bool opened = await tracker.WaitForOpenAsync(timeout, cts.Token);
                IsLaunching = false;

                // Não abriu (erro ao iniciar ou demorou demais): a Gameoteca continua visível, sem esconder nada.
                if (!opened) return;

                GameSessionStarted?.Invoke(this, game.Title);

                await tracker.WaitForExitAsync(cts.Token);
                GameSessionEnded?.Invoke(this, EventArgs.Empty);
            }
            catch (OperationCanceledException)
            {
                // O usuário cancelou o "carregando" ou reabriu a Gameoteca manualmente: não há o que restaurar.
            }
            catch (Exception ex)
            {
                _dialogs.ShowError($"Não foi possível acompanhar o jogo:\n{ex.Message}", "Erro");
                GameSessionEnded?.Invoke(this, EventArgs.Empty); // garante que a janela não fique escondida
            }
            finally
            {
                IsLaunching = false;
                _sessionCts = null;
                cts.Dispose();
                tracker?.Dispose();
            }
        }

        private static bool IsShortcutLike(GameItem g)
        {
            if (g.IsShortcut) return true;
            var fp = (g.FilePath ?? "").Trim();
            if (fp.StartsWith("steam://", StringComparison.OrdinalIgnoreCase)) return true;
            if (fp.StartsWith("com.epicgames.launcher://", StringComparison.OrdinalIgnoreCase)) return true;
            var ext = Path.GetExtension(fp).ToLowerInvariant();
            return ext == ".url" || ext == ".lnk";
        }

        // Devolve também o que a Gameoteca consegue acompanhar:
        //  - SteamUri: para links steam:// (acompanhados pelo registro da Steam);
        //  - Process:  só para atalhos .lnk, que abrem um programa direto. Links de outros launchers (Epic etc.)
        //    e arquivos .url não devolvem nada, porque o processo que o Windows abre ali NÃO é o jogo.
        private static (Process? Process, string? SteamUri) TryLaunchShortcut(GameItem g)
        {
            try
            {
                var uri = (g.LaunchUri ?? "").Trim();
                var fp = (g.FilePath ?? "").Trim();
                var target = !string.IsNullOrWhiteSpace(uri) ? uri : fp;
                if (string.IsNullOrWhiteSpace(target)) return (null, null);

                var process = Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });

                if (target.StartsWith("steam://", StringComparison.OrdinalIgnoreCase))
                    return (null, target);

                if (string.Equals(Path.GetExtension(target), ".lnk", StringComparison.OrdinalIgnoreCase))
                    return (process, null);

                return (null, null);
            }
            catch
            {
                return (null, null);
            }
        }

        [RelayCommand]
        private async Task ScanSelectedMapping(FolderMapping? map)
        {
            var target = map ?? SelectedMapping;
            if (target == null || !Directory.Exists(target.FolderPath)) return;

            // Varrer pastas (principalmente em HD lento, com milhares de arquivos) pode levar vários
            // segundos. Antes isso rodava na thread da interface e a janela congelava ("não respondendo").
            // Agora roda em segundo plano (Task.Run); a interface continua fluida.
            // Tiramos uma "foto" dos dados do mapeamento ANTES, na thread da UI, porque as coleções
            // observáveis não são seguras para ler de outra thread enquanto a tela pode alterá-las.
            var folderPath = target.FolderPath;
            var extensions = target.Extensions.ToList();
            var mappingPlatform = target.Plataform;
            var mappingEmulatorId = target.EmulatorId;

            List<GameItem> found;
            try
            {
                found = await Task.Run(() => _scanner.Scan(folderPath, extensions, mappingPlatform, mappingEmulatorId).ToList());
            }
            catch (Exception ex)
            {
                _dialogs.ShowError($"Erro ao procurar jogos na pasta:\n{ex.Message}", "Erro");
                return;
            }
            var existing = Games.Select(g => g.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var emu = Emulators.FirstOrDefault(e => e.Id == target.EmulatorId);
            var platName = emu?.Name ?? "PC";
            foreach (var g in found)
            {
                if (!existing.Contains(g.FilePath))
                {
                    g.EmulatorId = target.EmulatorId;
                    g.Plataform = platName;
                    Games.Add(g);
                }
            }
            await PersistAsync();
        }

        [RelayCommand] private async Task Save() => await PersistAsync();

        [RelayCommand]
        private async Task AddGame()
        {
            var filter = "Jogos / Atalhos (*.exe;*.url;*.lnk)|*.exe;*.url;*.lnk|Executável (*.exe)|*.exe|Atalho da Internet (*.url)|*.url|Atalho do Windows (*.lnk)|*.lnk";
            var f = _dialogs.PickFile("Add Jogo", filter);
            if (string.IsNullOrWhiteSpace(f)) return;
            var ext = Path.GetExtension(f).ToLowerInvariant();

            if (ext == ".url")
            {
                var uri = TryReadInternetShortcutUrl(f);
                var platform = DetectPlatformFromUri(uri);
                Games.Add(new GameItem { Title = Path.GetFileNameWithoutExtension(f), FilePath = f, Plataform = platform, IsShortcut = true, LaunchUri = uri });
                await PersistAsync();
                return;
            }

            if (ext == ".lnk")
            {
                Games.Add(new GameItem { Title = Path.GetFileNameWithoutExtension(f), FilePath = f, Plataform = "Atalho", IsShortcut = true, LaunchUri = null });
                await PersistAsync();
                return;
            }

            Games.Add(new GameItem { Title = Path.GetFileNameWithoutExtension(f), FilePath = f, Plataform = "PC", IsShortcut = false, LaunchUri = null });
            await PersistAsync();
        }

        private static string? TryReadInternetShortcutUrl(string filePath)
        {
            try
            {
                foreach (var line in File.ReadAllLines(filePath))
                {
                    var l = (line ?? "").Trim();
                    if (l.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))
                    {
                        var url = l.Substring(4).Trim();
                        return string.IsNullOrWhiteSpace(url) ? null : url;
                    }
                }
            }
            catch { }
            return null;
        }

        private static string DetectPlatformFromUri(string? uri)
        {
            var u = (uri ?? "").Trim();
            if (u.StartsWith("steam://", StringComparison.OrdinalIgnoreCase)) return "Steam";
            if (u.StartsWith("com.epicgames.launcher://", StringComparison.OrdinalIgnoreCase)) return "Epic";
            if (u.Contains("epicgames.com", StringComparison.OrdinalIgnoreCase)) return "Epic";
            return "Atalho";
        }

        [RelayCommand]
        private async Task AddEmulator()
        {
            var f = _dialogs.PickFile("Add Emulador", "*.exe|*.exe");
            if (f != null)
            {
                Emulators.Add(new Emulator { Name = Path.GetFileNameWithoutExtension(f), ExecutablePath = f });
                await PersistAsync();
            }
        }

        [RelayCommand]
        private async Task AddMapping()
        {
            var f = _dialogs.PickFolder("Pasta ROMs");
            if (f != null)
            {
                var newMap = new FolderMapping { FolderPath = f, Plataform = "PC", ExtensionsText = ".exe; .lnk; .url" };
                newMap.PropertyChanged += Mapping_PropertyChanged;
                Mappings.Add(newMap);
                await PersistAsync();
            }
        }

        // Busca a capa do jogo na internet (Steam/Wikipédia/link) e aplica a que o usuário escolher.
        [RelayCommand]
        private async Task SearchGameCover(GameItem? item)
        {
            var t = item ?? SelectedGame;
            if (t == null) return;

            var cover = _dialogs.PickOnlineCover(t.Title);
            if (cover == null) return; // cancelou

            try
            {
                // Gravar em disco vai para segundo plano (Task.Run) para não prender a interface,
                // principalmente em HD lento. Só atualizamos o ImagePath de volta na thread da UI.
                var path = await Task.Run(() => CoverSearchService.SaveCover(t.Id, cover.Bytes, cover.Extension));
                t.ImagePath = path;
                await PersistAsync();
            }
            catch (Exception ex)
            {
                _dialogs.ShowError($"Não foi possível salvar a capa:\n{ex.Message}", "Erro");
            }
        }

        [RelayCommand]
        private async Task ChangeGameImage(GameItem? item)
        {
            var t = item ?? SelectedGame;
            if (t != null)
            {
                var img = _dialogs.PickFile("Capa", "Img|*.jpg;*.png");
                if (img != null) { t.ImagePath = img; await PersistAsync(); }
            }
        }

        [RelayCommand]
        private async Task ResetAllSettings()
        {
            var confirm = _dialogs.AskConfirmation("Resetar Configurações", "Tem certeza que deseja apagar TODOS os jogos, emuladores e configurações?\n\nEsta ação não pode ser desfeita!");
            if (!confirm) return;

            try
            {
                Games.Clear();
                foreach (var m in Mappings) m.PropertyChanged -= Mapping_PropertyChanged;
                Mappings.Clear();
                Emulators.Clear();
                await _storage.ResetAsync();
                CoverSearchService.DeleteAllCovers(); // reset de verdade: não deixa capas baixadas para trás
                _dialogs.ShowMessage("Configurações resetadas com sucesso!", "Reset Concluído");
            }
            catch (Exception ex)
            {
                _dialogs.ShowError($"Erro ao resetar configurações: {ex.Message}", "Erro");
            }
        }
    }

    public class PlatformOption
    {
        public Guid? Id { get; set; }
        public string Name { get; set; } = "";
    }
}
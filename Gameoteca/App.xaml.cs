using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Gameoteca.Services;
using Gameoteca.ViewModels;

namespace Gameoteca
{
    public partial class App : Application
    {
        // Propriedade estática para acesso global ao serviço de joystick (opcional)
        public static JoystickService? JoystickService { get; private set; }

        // Tempo mínimo que a splash fica na tela e duração do fade-out (o mesmo de antes).
        private const int SplashMinimumMs = 3000;
        private const int SplashFadeMs = 500;

        // Quanto tempo a Gameoteca precisa ficar fora de foco antes de devolvermos memória ao Windows.
        // O atraso evita fazer a limpeza (que leva um instante) toda vez que você só clica em outra janela
        // por um segundo, ou quando abre um seletor de arquivos do próprio app.
        private const int TrimAfterDeactivatedMs = 3000;

        private DispatcherTimer? _trimTimer;

        /// <summary>
        /// Argumento que o Windows passa ao nos abrir no início da sessão (é o que "Iniciar com o Windows"
        /// registra). Serve para o app saber que NÃO foi o usuário quem o abriu.
        /// </summary>
        public const string StartupArgument = "--startup";

        protected override async void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // Foi o Windows que abriu o app ao ligar o PC? Nesse caso a splash de 3s é puro atraso: ninguém
            // está olhando para o app, e o Windows já está ocupado ligando. Pulamos a splash e abrimos o
            // mais rápido possível. Aberto manualmente (duplo clique), a splash continua como sempre foi.
            bool launchedByWindows = e.Args.Any(a => string.Equals(a, StartupArgument, StringComparison.OrdinalIgnoreCase));

            // 1) Detecta se o PC é forte ou fraco e aplica o perfil ANTES de criar qualquer janela
            //    (assim os cards já nascem sem sombra no modo econômico, em vez de criar e depois remover).
            PerformanceProfile.Initialize();

            // 2) Exibe a splash screen (sem fechamento automático), exceto quando aberto pelo Windows.
            //    A SplashScreen do WPF é uma janela NATIVA com thread própria: continua visível e com o
            //    fade funcionando mesmo enquanto a thread da interface está ocupada trabalhando.
            SplashScreen? splash = null;
            Task minimumSplashTime = Task.CompletedTask;
            if (!launchedByWindows)
            {
                splash = new SplashScreen("Assets/SPLASH.jpg");
                splash.Show(false);

                // Começa a contar o tempo mínimo da splash agora, em paralelo ao trabalho abaixo.
                minimumSplashTime = Task.Delay(SplashMinimumMs);
            }

            // 3) Todo o trabalho pesado acontece AGORA, "escondido", enquanto a splash está na tela
            //    (ou o mais cedo possível quando não há splash):
            //    - monta a janela principal (ler o XAML grande é a parte mais lenta em CPU fraca);
            //    - cria o ViewModel, que já começa a carregar a biblioteca do disco em segundo plano.
            //    Antes, o ViewModel só nascia DEPOIS da splash sumir, e o carregamento da biblioteca
            //    somava-se ao tempo de espera em vez de acontecer junto com ele.
            var mainWindow = new MainWindow();

            var joystick = new JoystickService(); // barato: o DirectInput só é criado em Start()
            JoystickService = joystick;

            var viewModel = new MainViewModel(joystick);
            mainWindow.DataContext = viewModel;

            // 4) Se há splash: espera completar o tempo mínimo e faz o fade-out.
            if (splash != null)
            {
                await minimumSplashTime;
                splash.Close(TimeSpan.FromSeconds(SplashFadeMs / 1000.0));

                // Aguarda o fade terminar completamente antes de mostrar a janela (evita sobreposição).
                await Task.Delay(SplashFadeMs);
            }

            // 5) Exibir a janela.
            mainWindow.Show();

            // 6) Iniciar o monitoramento do joystick só quando a interface estiver ociosa (ApplicationIdle),
            //    ou seja, DEPOIS de a janela já ter sido desenhada: assim o usuário vê o app primeiro e a
            //    inicialização do DirectInput não atrasa a primeira imagem na tela.
            //    (Precisa ser após Show para o DispatcherTimer do serviço funcionar corretamente.)
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => App.JoystickService?.Start()));

            // 7) Quando a biblioteca terminar de carregar, mostra o aviso de recuperação (se houver).
            //    Só agora, com a janela visível: antes ele aparecia por cima da splash.
            await viewModel.InitTask;
            viewModel.ShowStartupWarningIfAny();
        }

        // Disparado quando TODAS as janelas do app perdem o foco (ex.: você abriu um jogo).
        protected override void OnDeactivated(EventArgs e)
        {
            base.OnDeactivated(e);

            // Em PC forte não há motivo para mexer na memória: só o modo econômico faz isso.
            if (!PerformanceProfile.IsEconomy) return;

            if (_trimTimer == null)
            {
                _trimTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(TrimAfterDeactivatedMs) };
                _trimTimer.Tick += TrimTimer_Tick;
            }

            _trimTimer.Stop();
            _trimTimer.Start();
        }

        // Se você voltou para a Gameoteca antes do tempo, cancelamos a limpeza.
        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            _trimTimer?.Stop();
        }

        private void TrimTimer_Tick(object? sender, EventArgs e)
        {
            _trimTimer?.Stop();

            // Confirma que a Gameoteca continua realmente em segundo plano (e não, por exemplo,
            // um diálogo nativo do próprio app, que também "desativa" as janelas WPF por um instante).
            if (!Gameoteca.Services.JoystickService.IsAppInForeground)
                PerformanceProfile.TrimMemory();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            // Libera o controle (DirectInput é uma API nativa/COM) e para os timers ao fechar o app.
            App.JoystickService?.Dispose();
            base.OnExit(e);
        }
    }
}

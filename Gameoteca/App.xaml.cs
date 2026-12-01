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

        protected override async void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // 1) Detecta se o PC é forte ou fraco e aplica o perfil ANTES de criar qualquer janela
            //    (assim os cards já nascem sem sombra no modo econômico, em vez de criar e depois remover).
            PerformanceProfile.Initialize();

            // 2) Exibe a splash screen (sem fechamento automático).
            //    A SplashScreen do WPF é uma janela NATIVA com thread própria: continua visível e com o
            //    fade funcionando mesmo enquanto a thread da interface está ocupada trabalhando.
            var splash = new SplashScreen("Assets/SPLASH.jpg");
            splash.Show(false);

            // Começa a contar o tempo mínimo da splash agora, em paralelo ao trabalho abaixo.
            var minimumSplashTime = Task.Delay(SplashMinimumMs);

            // 3) Constrói a janela principal ENQUANTO a splash está na tela, sem exibi-la ainda.
            //    Ler e montar o XAML da janela (que é grande) é a parte mais lenta da abertura em CPU fraca.
            //    Antes isso só começava DEPOIS da splash sumir, deixando um "buraco" sem nada na tela.
            //    Agora o trabalho acontece "escondido" atrás da splash, e o tempo de espera é aproveitado.
            var mainWindow = new MainWindow();

            // 4) Espera completar o tempo mínimo da splash e inicia o fade-out.
            await minimumSplashTime;
            splash.Close(TimeSpan.FromSeconds(SplashFadeMs / 1000.0));

            // Aguarda o fade terminar completamente antes de mostrar a janela (evita sobreposição).
            await Task.Delay(SplashFadeMs);

            // 5) Criar o serviço de joystick e o ViewModel, e ligá-los à janela já pronta.
            JoystickService = new JoystickService();
            mainWindow.DataContext = new MainViewModel(JoystickService);

            // 6) Exibir a janela.
            mainWindow.Show();

            // 7) Iniciar o monitoramento do joystick (precisa ser após a janela ser mostrada para o DispatcherTimer funcionar corretamente)
            JoystickService.Start();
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

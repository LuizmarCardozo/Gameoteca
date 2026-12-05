using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Gameoteca.Services;
using Gameoteca.ViewModels;

namespace Gameoteca
{
    public partial class MainWindow : Window
    {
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

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            if (DataContext is MainViewModel vm)
            {
                vm.OpenContextMenuRequested += Vm_OpenContextMenuRequested;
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
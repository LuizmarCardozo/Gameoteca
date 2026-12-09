using System;
using System.Diagnostics;

namespace Gameoteca.Services
{
    /// <summary>
    /// Ícone da Gameoteca na bandeja do Windows (a área junto ao relógio, onde ficam os "ícones ocultos").
    /// Enquanto você joga, a janela some e este ícone é o jeito de trazê-la de volta manualmente:
    /// clique no ícone ou botão direito > "Abrir Gameoteca".
    ///
    /// O WPF não tem ícone de bandeja próprio, então usamos o NotifyIcon do Windows Forms. As classes
    /// vêm sempre com o nome completo (System.Windows.Forms...) para não confundir com as do WPF.
    /// </summary>
    public sealed class TrayService : IDisposable
    {
        private readonly Action _onOpen;
        private readonly Action _onExit;
        private System.Windows.Forms.NotifyIcon? _notifyIcon;
        private System.Windows.Forms.ContextMenuStrip? _menu;

        public TrayService(Action onOpen, Action onExit)
        {
            _onOpen = onOpen;
            _onExit = onExit;
        }

        /// <summary>
        /// Mostra o ícone. Devolve false se não conseguiu criá-lo. Nesse caso quem chama NÃO pode esconder a janela:
        /// sem o ícone, o usuário não teria como reabrir o app enquanto o jogo roda.
        /// </summary>
        public bool Show(string tooltip)
        {
            try
            {
                if (_notifyIcon == null)
                {
                    _menu = new System.Windows.Forms.ContextMenuStrip();
                    _menu.Items.Add("Abrir Gameoteca", null, (_, _) => _onOpen());
                    _menu.Items.Add("Fechar Gameoteca", null, (_, _) => _onExit());

                    _notifyIcon = new System.Windows.Forms.NotifyIcon
                    {
                        Icon = LoadIcon(),
                        ContextMenuStrip = _menu
                    };

                    // Clique com o botão ESQUERDO abre a janela (o direito já abre o menu acima).
                    _notifyIcon.MouseClick += (_, e) =>
                    {
                        if (e.Button == System.Windows.Forms.MouseButtons.Left) _onOpen();
                    };
                }

                // O Windows limita o texto do ícone a 63 caracteres.
                _notifyIcon.Text = tooltip.Length > 63 ? tooltip[..63] : tooltip;
                _notifyIcon.Visible = true;
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Bandeja] Falha ao criar o ícone: {ex.Message}");
                return false;
            }
        }

        /// <summary>Esconde o ícone (o objeto é mantido para ser reaproveitado na próxima vez).</summary>
        public void Hide()
        {
            if (_notifyIcon != null)
                _notifyIcon.Visible = false;
        }

        // O ícone do próprio programa (o mesmo do .exe). Se não der para ler, usa um ícone genérico do Windows.
        private static System.Drawing.Icon LoadIcon()
        {
            try
            {
                var path = Environment.ProcessPath;
                if (path != null)
                {
                    var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
                    if (icon != null) return icon;
                }
            }
            catch { /* usa o genérico abaixo */ }

            return System.Drawing.SystemIcons.Application;
        }

        public void Dispose()
        {
            // Importante: liberar o ícone ao sair. Se não, ele pode ficar "fantasma" na bandeja
            // até o mouse passar por cima.
            if (_notifyIcon != null)
            {
                _notifyIcon.Visible = false;
                _notifyIcon.Dispose();
                _notifyIcon = null;
            }
            _menu?.Dispose();
            _menu = null;
        }
    }
}

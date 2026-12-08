using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MiPOS.Datos;
using MiPOS.Modelos;

namespace MiPOS.Servicios
{
    public static class AutorizacionAdminService
    {
        public static bool SolicitarAutorizacion(Window? owner, string descripcionAccion)
        {
            var repoUsuarios = new RepositorioUsuarios();

            var dlg = new Window
            {
                Title = "Autorización de Administrador",
                Width = 415,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.NoResize,
                Owner = owner,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DCE6DE")),
                FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI")
            };

            var card = new Border
            {
                Margin = new Thickness(16),
                Padding = new Thickness(20),
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F7FAF7")),
                BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#B7CCB9")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14)
            };

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = "Permiso de Administrador Requerido",
                FontSize = 16.5,
                FontWeight = FontWeights.ExtraBold,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#143628"))
            });
            stack.Children.Add(new TextBlock
            {
                Text = descripcionAccion,
                FontSize = 12.5,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#4B6659")),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 14)
            });

            stack.Children.Add(new TextBlock
            {
                Text = "Usuario Administrador *:",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#143628")),
                Margin = new Thickness(0, 0, 0, 4)
            });

            var txtUser = new TextBox
            {
                Height = 35,
                Padding = new Thickness(10, 4, 10, 4),
                FontSize = 13,
                VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 10)
            };
            stack.Children.Add(txtUser);

            stack.Children.Add(new TextBlock
            {
                Text = "Contraseña *:",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#143628")),
                Margin = new Thickness(0, 0, 0, 4)
            });

            var txtPass = new PasswordBox
            {
                Height = 35,
                Padding = new Thickness(10, 4, 10, 4),
                FontSize = 13,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(txtPass);

            var txtError = new TextBlock
            {
                Visibility = Visibility.Collapsed,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#A32B2B")),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 10, 0, 0)
            };
            stack.Children.Add(txtError);

            var botones = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 16, 0, 0)
            };

            var btnCancelar = new Button
            {
                Content = "Cancelar",
                Height = 35,
                Padding = new Thickness(14, 0, 14, 0),
                Margin = new Thickness(0, 0, 8, 0),
                Cursor = Cursors.Hand
            };

            var btnAutorizar = new Button
            {
                Content = "Autorizar",
                Height = 35,
                Padding = new Thickness(16, 0, 16, 0),
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1E4D3B")),
                Foreground = Brushes.White,
                FontWeight = FontWeights.Bold,
                Cursor = Cursors.Hand
            };

            bool autorizado = false;

            void Validar()
            {
                string u = txtUser.Text.Trim();
                string p = txtPass.Password;
                if (string.IsNullOrWhiteSpace(u) || string.IsNullOrWhiteSpace(p))
                {
                    txtError.Text = "Ingresa usuario y contraseña de administrador.";
                    txtError.Visibility = Visibility.Visible;
                    return;
                }

                var res = repoUsuarios.ValidarLogin(u, p);
                if (!res.Exitoso || res.Usuario == null)
                {
                    txtError.Text = res.Mensaje;
                    txtError.Visibility = Visibility.Visible;
                    txtPass.Clear();
                    txtPass.Focus();
                    return;
                }

                if (!EsAdministrador(res.Usuario))
                {
                    txtError.Text = "El usuario ingresado no tiene rol de Administrador.";
                    txtError.Visibility = Visibility.Visible;
                    txtPass.Clear();
                    txtUser.Focus();
                    return;
                }

                autorizado = true;
                dlg.DialogResult = true;
                dlg.Close();
            }

            btnCancelar.Click += (_, _) => dlg.Close();
            btnAutorizar.Click += (_, _) => Validar();
            txtUser.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; txtPass.Focus(); } };
            txtPass.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Validar(); } };

            botones.Children.Add(btnCancelar);
            botones.Children.Add(btnAutorizar);
            stack.Children.Add(botones);

            card.Child = stack;
            dlg.Content = card;
            dlg.Loaded += (_, _) => txtUser.Focus();
            dlg.ShowDialog();

            return autorizado;
        }

        public static bool EsAdministrador(Usuario u)
        {
            if (u.NombreUsuario.Equals("admin", StringComparison.OrdinalIgnoreCase))
                return true;

            foreach (var prop in new[] { "Rol", "TipoUsuario", "Perfil", "Nivel" })
            {
                var p = u.GetType().GetProperty(prop);
                string? val = p?.GetValue(u)?.ToString();
                if (!string.IsNullOrWhiteSpace(val) && val.Contains("Admin", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            var pAdmin = u.GetType().GetProperty("EsAdministrador");
            return pAdmin?.GetValue(u) is bool b && b;
        }
    }
}
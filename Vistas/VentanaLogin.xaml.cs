using System;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using MiPOS.Datos;
using MiPOS.Servicios;

namespace MiPOS.Vistas
{
    public partial class VentanaLogin : Window
    {
        private readonly RepositorioUsuarios _repositorioUsuarios = new();

        private bool _passwordVisible;
        private bool _sincronizandoPassword;
        private bool _validandoEnCurso;
        private Storyboard? _spinnerStoryboard;

        public VentanaLogin()
        {
            InitializeComponent();
            _repositorioUsuarios.AsegurarUsuarioInicial();
            ConfigurarAnimacionSpinner();

            Loaded += (_, _) =>
            {
                TxtUsuario.Focus();
                TxtUsuario.SelectAll();
            };
        }

        // =========================================================================
        // 1. ESTADOS VISUALES DE FOCO Y PLACEHOLDERS
        // =========================================================================
        private void InputUsuario_FocusChanged(object sender, RoutedEventArgs e)
        {
            bool enfocado = TxtUsuario.IsKeyboardFocused;
            BorderUsuario.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(
                enfocado ? "#1E4D3B" : "#AEC6B2"));
            BorderUsuario.BorderThickness = new Thickness(enfocado ? 1.8 : 1.2);
            IconoUsuario.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(
                enfocado ? "#1E4D3B" : "#658274"));
        }

        private void InputPassword_FocusChanged(object sender, RoutedEventArgs e)
        {
            bool enfocado = TxtPassword.IsKeyboardFocused || TxtPasswordVisible.IsKeyboardFocused;
            BorderPassword.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(
                enfocado ? "#1E4D3B" : "#AEC6B2"));
            BorderPassword.BorderThickness = new Thickness(enfocado ? 1.8 : 1.2);
            IconoCandado.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(
                enfocado ? "#1E4D3B" : "#658274"));
        }

        private void TxtUsuario_TextChanged(object sender, TextChangedEventArgs e)
        {
            PlaceholderUsuario.Visibility = string.IsNullOrEmpty(TxtUsuario.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
            OcultarError();
        }

        // =========================================================================
        // 2. SINCRONIZACIÓN Y BOTÓN "OJO" DE CONTRASEÑA
        // =========================================================================
        private string ObtenerPasswordActual() =>
            _passwordVisible ? TxtPasswordVisible.Text : TxtPassword.Password;

        private void LimpiarCamposPassword()
        {
            _sincronizandoPassword = true;
            TxtPassword.Clear();
            TxtPasswordVisible.Clear();
            _sincronizandoPassword = false;
            ActualizarPlaceholderPassword();
        }

        private void EnfocarCampoPassword()
        {
            if (_passwordVisible)
            {
                TxtPasswordVisible.Focus();
                TxtPasswordVisible.CaretIndex = TxtPasswordVisible.Text.Length;
            }
            else
            {
                TxtPassword.Focus();
            }
        }

        private void TxtPassword_PasswordChanged(object sender, RoutedEventArgs e)
        {
            if (_sincronizandoPassword) return;
            _sincronizandoPassword = true;
            TxtPasswordVisible.Text = TxtPassword.Password;
            _sincronizandoPassword = false;

            ActualizarPlaceholderPassword();
            OcultarError();
        }

        private void TxtPasswordVisible_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_sincronizandoPassword) return;
            _sincronizandoPassword = true;
            TxtPassword.Password = TxtPasswordVisible.Text;
            _sincronizandoPassword = false;

            ActualizarPlaceholderPassword();
            OcultarError();
        }

        private void ActualizarPlaceholderPassword()
        {
            PlaceholderPassword.Visibility = string.IsNullOrEmpty(ObtenerPasswordActual())
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void BtnTogglePassword_Click(object sender, RoutedEventArgs e)
        {
            _passwordVisible = !_passwordVisible;

            if (_passwordVisible)
            {
                TxtPasswordVisible.Text = TxtPassword.Password;
                TxtPassword.Visibility = Visibility.Collapsed;
                TxtPasswordVisible.Visibility = Visibility.Visible;
                IconoOjoVer.Visibility = Visibility.Collapsed;
                IconoOjoOcultar.Visibility = Visibility.Visible;
                BtnTogglePassword.ToolTip = "Ocultar contraseña";

                TxtPasswordVisible.Focus();
                TxtPasswordVisible.CaretIndex = TxtPasswordVisible.Text.Length;
            }
            else
            {
                TxtPassword.Password = TxtPasswordVisible.Text;
                TxtPasswordVisible.Visibility = Visibility.Collapsed;
                TxtPassword.Visibility = Visibility.Visible;
                IconoOjoOcultar.Visibility = Visibility.Collapsed;
                IconoOjoVer.Visibility = Visibility.Visible;
                BtnTogglePassword.ToolTip = "Mostrar contraseña";

                TxtPassword.Focus();
                MoverCursorAlFinalPasswordBox(TxtPassword);
            }
        }

        private static void MoverCursorAlFinalPasswordBox(PasswordBox pb)
        {
            pb.GetType()
              .GetMethod("Select", BindingFlags.Instance | BindingFlags.NonPublic)?
              .Invoke(pb, new object[] { pb.Password.Length, 0 });
        }

        // =========================================================================
        // 3. NAVEGACIÓN RÁPIDA CON TECLADO (ENTER / ESC)
        // =========================================================================
        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && !_validandoEnCurso)
            {
                e.Handled = true;
                DialogResult = false;
                Close();
            }
        }

        private void TxtUsuario_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;

            if (_passwordVisible)
            {
                TxtPasswordVisible.Focus();
                TxtPasswordVisible.SelectAll();
            }
            else
            {
                TxtPassword.Focus();
                TxtPassword.SelectAll();
            }
        }

        private async void TxtPassword_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            await EjecutarLoginAsync();
        }

        private async void BtnEntrar_Click(object sender, RoutedEventArgs e) =>
            await EjecutarLoginAsync();

        // =========================================================================
        // 4. VALIDACIÓN DE LOGIN CON ESTADO DE CARGA Y BANNER DE ERROR
        // =========================================================================
        private async Task EjecutarLoginAsync()
        {
            if (_validandoEnCurso) return;

            OcultarError();

            string usuario = TxtUsuario.Text.Trim();
            string password = ObtenerPasswordActual();

            if (string.IsNullOrWhiteSpace(usuario) || string.IsNullOrWhiteSpace(password))
            {
                MostrarError("Ingresa tu usuario y contraseña.");
                if (string.IsNullOrWhiteSpace(usuario))
                    TxtUsuario.Focus();
                else
                    EnfocarCampoPassword();
                return;
            }

            EstablecerEstadoCargando(true);

            try
            {
                var resultado = await Task.Run(() =>
                {
                    System.Threading.Thread.Sleep(180);
                    return _repositorioUsuarios.ValidarLogin(usuario, password);
                });

                if (!resultado.Exitoso || resultado.Usuario == null)
                {
                    MostrarError(resultado.Mensaje);
                    LimpiarCamposPassword();
                    EnfocarCampoPassword();
                    return;
                }

                SesionActual.IniciarSesion(resultado.Usuario);
                DialogResult = true;
                Close();
            }
            catch (Exception ex)
            {
                MostrarError($"Error al validar el acceso: {ex.Message}");
            }
            finally
            {
                EstablecerEstadoCargando(false);
            }
        }

        private void MostrarError(string mensaje)
        {
            TxtMensajeError.Text = mensaje;
            BannerError.Visibility = Visibility.Visible;
        }

        private void OcultarError()
        {
            TxtMensajeError.Text = string.Empty;
            if (BannerError.Visibility == Visibility.Visible)
                BannerError.Visibility = Visibility.Collapsed;
        }

        // =========================================================================
        // 5. CONTROL DE ESTADO DE CARGA (SPINNER)
        // =========================================================================
        private void ConfigurarAnimacionSpinner()
        {
            var anim = new DoubleAnimation
            {
                From = 0,
                To = 360,
                Duration = TimeSpan.FromSeconds(0.85),
                RepeatBehavior = RepeatBehavior.Forever
            };

            Storyboard.SetTarget(anim, SpinnerRotate);
            Storyboard.SetTargetProperty(anim, new PropertyPath(RotateTransform.AngleProperty));

            _spinnerStoryboard = new Storyboard();
            _spinnerStoryboard.Children.Add(anim);
        }

        private void EstablecerEstadoCargando(bool cargando)
        {
            _validandoEnCurso = cargando;
            BtnEntrar.IsEnabled = !cargando;
            TxtUsuario.IsEnabled = !cargando;
            TxtPassword.IsEnabled = !cargando;
            TxtPasswordVisible.IsEnabled = !cargando;
            BtnTogglePassword.IsEnabled = !cargando;

            TxtBtnNormal.Visibility = cargando ? Visibility.Collapsed : Visibility.Visible;
            PanelBtnCargando.Visibility = cargando ? Visibility.Visible : Visibility.Collapsed;

            if (cargando) _spinnerStoryboard?.Begin();
            else _spinnerStoryboard?.Stop();
        }
    }
}
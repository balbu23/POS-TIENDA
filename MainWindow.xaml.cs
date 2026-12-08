using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using MiPOS.Datos;
using MiPOS.Modelos;
using MiPOS.Servicios;
using MiPOS.Vistas;

namespace MiPOS
{
    public partial class MainWindow : Window
    {
        private readonly RepositorioProductos _repoProductos = new();
        private readonly RepositorioVentas _repoVentas = new();
        private readonly ServicioInactividad? _inactividad;
        private readonly DispatcherTimer? _relojTimer;

        private readonly List<ItemVenta> _carrito = new();
        private readonly Queue<List<ItemVenta>> _cuentasPausadas = new();
        private CorteCaja? _corteActual;

        public MainWindow()
        {
            InitializeComponent();

            if (!SesionActual.EstaAutenticado || SesionActual.UsuarioActivo == null)
            {
                Close();
                return;
            }

            TxtCajero.Text = $"Usuario: {SesionActual.UsuarioActivo.Nombre} ({SesionActual.UsuarioActivo.Rol})";
            _corteActual = _repoVentas.AbrirCorteCaja(SesionActual.UsuarioActivo.Id, 0);
            ActualizarEstadoCorte();
            RefrescarCarrito();

            _inactividad = new ServicioInactividad(TimeSpan.FromMinutes(10), CerrarPorInactividad);
            _inactividad.Iniciar();

            ActualizarFechaHora();
            _relojTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            _relojTimer.Tick += (_, _) => ActualizarFechaHora();
            _relojTimer.Start();

            EnfocarEscaneo();
        }

        private void CerrarPorInactividad()
        {
            Dispatcher.Invoke(() =>
            {
                _relojTimer?.Stop();
                SesionActual.CerrarSesion();
                MessageBox.Show("La sesión se cerró por inactividad.", "Sesión expirada", MessageBoxButton.OK, MessageBoxImage.Information);
                Close();
            });
        }

        private void ActualizarEstadoCorte()
        {
            TxtCorteEstado.Text = _corteActual != null
                ? $"Turno #{_corteActual.Id} ({_corteActual.Estado})"
                : "Sin turno abierto";
        }

        private void EnfocarEscaneo()
        {
            TxtCodigoEscaneo.Focus();
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            SesionActual.RegistrarActividad();

            switch (e.Key)
            {
                case Key.F1:
                    e.Handled = true;
                    CobrarVenta();
                    break;
                case Key.F2:
                    e.Handled = true;
                    AbrirBusqueda();
                    break;
                case Key.F3:
                    e.Handled = true;
                    TxtCantidadInput.SelectAll();
                    TxtCantidadInput.Focus();
                    break;
                case Key.F4:
                    e.Handled = true;
                    PausarCuenta();
                    break;
                case Key.F5:
                    e.Handled = true;
                    ReanudarCuenta();
                    break;
                case Key.F8:
                    e.Handled = true;
                    AbrirCorteCaja();
                    break;
                case Key.Delete:
                    if (GridCarrito.SelectedItem != null)
                    {
                        e.Handled = true;
                        QuitarSeleccionado();
                    }
                    break;
                case Key.Escape:
                    if (_carrito.Count > 0)
                    {
                        e.Handled = true;
                        CancelarVentaActual();
                    }
                    break;
            }
        }

        private void TxtCodigoEscaneo_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter)
                return;

            e.Handled = true;
            string codigo = TxtCodigoEscaneo.Text.Trim();
            TxtCodigoEscaneo.Clear();

            if (string.IsNullOrWhiteSpace(codigo))
                return;

            var producto = _repoProductos.ObtenerPorCodigo(codigo);
            if (producto == null)
            {
                MessageBox.Show($"No se encontró producto con código '{codigo}'.", "Producto no encontrado", MessageBoxButton.OK, MessageBoxImage.Warning);
                EnfocarEscaneo();
                return;
            }

            AgregarProductoAlCarrito(producto);
            EnfocarEscaneo();
        }

        private decimal LeerCantidadEntrada(bool esGranel)
        {
            string texto = TxtCantidadInput.Text.Trim().Replace(',', '.');
            if (!decimal.TryParse(texto, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal cant) || cant <= 0)
                return 1;

            return esGranel ? cant : Math.Round(cant, 0);
        }

        private void AgregarProductoAlCarrito(Producto producto)
        {
            decimal cantidad = LeerCantidadEntrada(producto.EsGranel);
            if (cantidad <= 0) cantidad = 1;

            var existente = _carrito.Find(x => x.ProductoId == producto.Id);
            if (existente != null)
            {
                existente.Cantidad += cantidad;
            }
            else
            {
                _carrito.Add(new ItemVenta
                {
                    ProductoId = producto.Id,
                    CodigoBarras = producto.CodigoBarras,
                    Nombre = producto.Nombre,
                    EsGranel = producto.EsGranel,
                    UnidadMedida = producto.UnidadMedida,
                    Cantidad = cantidad,
                    PrecioUnitario = producto.PrecioVenta,
                    CostoUnitario = producto.CostoPromedio
                });
            }

            // Regresar cantidad a 1 después de agregar para escaneo continuo rápido
            TxtCantidadInput.Text = "1";
            RefrescarCarrito();
        }

        private void RefrescarCarrito()
        {
            GridCarrito.ItemsSource = null;
            GridCarrito.ItemsSource = _carrito;

            decimal subtotal = 0;
            decimal articulos = 0;
            foreach (var item in _carrito)
            {
                subtotal += item.Subtotal;
                articulos += item.Cantidad;
            }

            TxtArticulos.Text = articulos.ToString("0.###");
            TxtSubtotal.Text = subtotal.ToString("C2");
            TxtTotal.Text = subtotal.ToString("C2");

            if (BtnReanudar.Content is StackPanel panelReanudar)
            {
                foreach (var hijo in panelReanudar.Children)
                {
                    if (hijo is TextBlock tb && tb.Text.StartsWith("Reanudar"))
                    {
                        tb.Text = $"Reanudar (F5) [{_cuentasPausadas.Count}]";
                        break;
                    }
                }
            }

            ActualizarEstadoCarritoVacio();
        }

        private void BtnBuscar_Click(object sender, RoutedEventArgs e) => AbrirBusqueda();

        private void AbrirBusqueda()
        {
            var ventana = new VentanaBusqueda { Owner = this };
            if (ventana.ShowDialog() == true && ventana.ProductoSeleccionado != null)
            {
                AgregarProductoAlCarrito(ventana.ProductoSeleccionado);
            }
            EnfocarEscaneo();
        }

        private void BtnCobrar_Click(object sender, RoutedEventArgs e) => CobrarVenta();

        private void CobrarVenta()
        {
            if (_carrito.Count == 0)
            {
                MessageBox.Show("Agrega al menos un producto antes de cobrar.", "Carrito vacío", MessageBoxButton.OK, MessageBoxImage.Information);
                EnfocarEscaneo();
                return;
            }

            try
            {
                decimal total = 0;
                foreach (var item in _carrito) total += item.Subtotal;

                var ventanaCobro = new VentanaCobro(total) { Owner = this };
                if (ventanaCobro.ShowDialog() != true)
                {
                    EnfocarEscaneo();
                    return;
                }

                int usuarioId = SesionActual.UsuarioActivo!.Id;
                var res = _repoVentas.RegistrarVenta(_carrito, ventanaCobro.PagosAplicados, usuarioId);

                if (!res.Exitoso)
                {
                    MessageBox.Show(res.Mensaje, "Error al cobrar", MessageBoxButton.OK, MessageBoxImage.Warning);
                    EnfocarEscaneo();
                    return;
                }

                _carrito.Clear();
                RefrescarCarrito();
                MessageBox.Show($"{res.Mensaje}\nCambio a entregar: {res.Cambio:C2}", "Venta exitosa", MessageBoxButton.OK, MessageBoxImage.Information);
                EnfocarEscaneo();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ocurrió un error al abrir o procesar el cobro:\n{ex.Message}",
                    "Error en cobro", MessageBoxButton.OK, MessageBoxImage.Error);
                EnfocarEscaneo();
            }
        }

        private bool AutorizarAccionSensible(string motivo)
        {
            if (SesionActual.EsSupervisorOAdmin())
                return true;

            var pinWin = new VentanaPinSupervisor(motivo) { Owner = this };
            return pinWin.ShowDialog() == true && pinWin.SupervisorAutorizador != null;
        }

        private void BtnQuitar_Click(object sender, RoutedEventArgs e) => QuitarSeleccionado();

        private void QuitarSeleccionado()
        {
            if (GridCarrito.SelectedItem is not ItemVenta item)
                return;

            if (!AutorizarAccionSensible($"Quitar '{item.Nombre}' del carrito"))
            {
                EnfocarEscaneo();
                return;
            }

            _carrito.Remove(item);
            RefrescarCarrito();
            EnfocarEscaneo();
        }

        private void BtnCancelarVenta_Click(object sender, RoutedEventArgs e) => CancelarVentaActual();

        private void CancelarVentaActual()
        {
            if (_carrito.Count == 0)
                return;

            if (!AutorizarAccionSensible("Cancelar venta en curso con artículos"))
            {
                EnfocarEscaneo();
                return;
            }

            _carrito.Clear();
            RefrescarCarrito();
            EnfocarEscaneo();
        }

        private void BtnPausar_Click(object sender, RoutedEventArgs e) => PausarCuenta();

        private void PausarCuenta()
        {
            if (_carrito.Count == 0)
            {
                EnfocarEscaneo();
                return;
            }

            _cuentasPausadas.Enqueue(new List<ItemVenta>(_carrito));
            _carrito.Clear();
            RefrescarCarrito();
            EnfocarEscaneo();
        }

        private void BtnReanudar_Click(object sender, RoutedEventArgs e) => ReanudarCuenta();

        private void ReanudarCuenta()
        {
            if (_cuentasPausadas.Count == 0)
            {
                EnfocarEscaneo();
                return;
            }

            if (_carrito.Count > 0)
            {
                MessageBox.Show("Termina o pausa la venta actual antes de reanudar otra.", "Cuenta activa", MessageBoxButton.OK, MessageBoxImage.Information);
                EnfocarEscaneo();
                return;
            }

            var recuperada = _cuentasPausadas.Dequeue();
            _carrito.AddRange(recuperada);
            RefrescarCarrito();
            EnfocarEscaneo();
        }

        private void BtnCorte_Click(object sender, RoutedEventArgs e) => AbrirCorteCaja();

        private void AbrirCorteCaja()
        {
            if (_corteActual == null || _corteActual.Estado != "Abierto")
                _corteActual = _repoVentas.AbrirCorteCaja(SesionActual.UsuarioActivo!.Id, 0);

            var corteWin = new VentanaCorteCaja(_corteActual) { Owner = this };
            if (corteWin.ShowDialog() == true)
            {
                _corteActual = _repoVentas.AbrirCorteCaja(SesionActual.UsuarioActivo!.Id, 0);
                ActualizarEstadoCorte();
            }
            EnfocarEscaneo();
        }

        private void BtnCuentasEnvases_Click(object sender, RoutedEventArgs e)
        {
            var win = new VentanaCuentasEnvases { Owner = this };
            win.ShowDialog();
            EnfocarEscaneo();
        }

        private void BtnHerramientas_Click(object sender, RoutedEventArgs e)
        {
            var win = new VentanaHerramientasPOS { Owner = this };
            win.ShowDialog();
            EnfocarEscaneo();
        }

        private void BtnRecepcion_Click(object sender, RoutedEventArgs e)
        {
            var win = new VentanaRecepcionProductos { Owner = this };
            win.ShowDialog();
            EnfocarEscaneo();
        }

        private void BtnMermas_Click(object sender, RoutedEventArgs e)
        {
            var win = new VentanaMermas { Owner = this };
            win.ShowDialog();
            EnfocarEscaneo();
        }

        private void BtnReportes_Click(object sender, RoutedEventArgs e)
        {
            var win = new VentanaReportes { Owner = this };
            win.ShowDialog();
            EnfocarEscaneo();
        }

        private void BtnCatalogo_Click(object sender, RoutedEventArgs e)
        {
            var win = new VentanaCatalogoProductos { Owner = this };
            win.ShowDialog();
            EnfocarEscaneo();
        }

        private void TxtCodigoEscaneo_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (TxtPlaceholderEscaneo != null)
            {
                TxtPlaceholderEscaneo.Visibility = string.IsNullOrEmpty(TxtCodigoEscaneo.Text)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
        }

        private void ActualizarEstadoCarritoVacio()
        {
            if (OverlayCarritoVacio == null) return;

            var storyboard = (Storyboard)FindResource("AnimacionCarritoFlotante");
            if (_carrito.Count == 0)
            {
                OverlayCarritoVacio.Visibility = Visibility.Visible;
                storyboard.Begin(this, isControllable: true);
            }
            else
            {
                storyboard.Stop(this);
                OverlayCarritoVacio.Visibility = Visibility.Collapsed;
            }
        }

        private void ActualizarFechaHora()
        {
            if (TxtFechaHora == null) return;
            var cultura = new CultureInfo("es-MX");
            string fecha = DateTime.Now.ToString("dddd, dd MMM yyyy", cultura);
            fecha = char.ToUpper(fecha[0], cultura) + fecha[1..];
            string hora = DateTime.Now.ToString("HH:mm:ss", cultura);
            TxtFechaHora.Text = $"{fecha}  •  {hora}";
        }

        private void BtnCerrarSesion_Click(object sender, RoutedEventArgs e)
        {
            if (_carrito.Count > 0)
            {
                MessageBox.Show("Termina, pausa o cancela la venta actual antes de cerrar sesión.",
                    "Venta en curso", MessageBoxButton.OK, MessageBoxImage.Information);
                EnfocarEscaneo();
                return;
            }

            var resp = MessageBox.Show("¿Deseas cerrar la sesión actual?",
                "Cerrar sesión", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (resp != MessageBoxResult.Yes)
            {
                EnfocarEscaneo();
                return;
            }

            _relojTimer?.Stop();
            _inactividad?.Detener();
            SesionActual.CerrarSesion();
            Close();
        }
    }
}
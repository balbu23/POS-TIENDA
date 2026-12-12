using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Printing;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using MiPOS.Datos;
using MiPOS.Modelos;
using MiPOS.Servicios;

namespace MiPOS.Vistas
{
    public partial class VentanaDevolucionCambio : Window
    {
        private readonly RepositorioProductos _repoProductos = new();
        private readonly RepositorioMovimientosInventario _repoMovimientos = new();

        private static readonly string RutaHistorialVentas = Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "Data", "historial_ventas_pos.json");

        private static readonly string RutaTicketsInvalidados = Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "Data", "tickets_devueltos_invalidados.json");

        private List<Producto> _catalogoProductos = new();
        private List<TicketVentaHistorial> _ventasDisponibles = new();
        private Dictionary<string, RegistroTicketInvalidado> _ticketsInvalidados = new(StringComparer.OrdinalIgnoreCase);

        private TicketVentaHistorial? _ticketActual;
        private bool _modoCambioActivo = false;

        private readonly ObservableCollection<LineaDevolucionTicket> _lineasDevolucion = new();
        private readonly ObservableCollection<LineaProductoNuevo> _lineasNuevas = new();

        public ResultadoDevolucionCambio? ResultadoOperacion { get; private set; }

        public VentanaDevolucionCambio(string? folioInicial = null)
        {
            InitializeComponent();

            IcArticulosTicket.ItemsSource = _lineasDevolucion;
            IcProductosNuevos.ItemsSource = _lineasNuevas;

            CargarTicketsInvalidados();
            EstablecerModoOperacion(esCambio: false, enfocarBuscador: false);
            CargarDatosIniciales(folioInicial);
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (PopupSugerenciasCambio.IsOpen)
                {
                    PopupSugerenciasCambio.IsOpen = false;
                    e.Handled = true;
                    return;
                }
                e.Handled = true;
                BtnCerrar_Click(sender, e);
            }
        }

        // =========================================================================
        // PERSISTENCIA DE REGLA ESTRICTA: 1 SOLO CAMBIO / DEVOLUCIÓN POR TICKET
        // =========================================================================
        private void CargarTicketsInvalidados()
        {
            _ticketsInvalidados = new Dictionary<string, RegistroTicketInvalidado>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(RutaTicketsInvalidados)) return;
                var lista = JsonSerializer.Deserialize<List<RegistroTicketInvalidado>>(
                    File.ReadAllText(RutaTicketsInvalidados)) ?? new List<RegistroTicketInvalidado>();

                foreach (var item in lista)
                {
                    if (!string.IsNullOrWhiteSpace(item.FolioTicketOriginal))
                        _ticketsInvalidados[item.FolioTicketOriginal.Trim()] = item;
                }
            }
            catch { }
        }

        private void GuardarTicketInvalidado(RegistroTicketInvalidado registro)
        {
            _ticketsInvalidados[registro.FolioTicketOriginal] = registro;
            try
            {
                string? dir = Path.GetDirectoryName(RutaTicketsInvalidados);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                string json = JsonSerializer.Serialize(_ticketsInvalidados.Values.ToList(),
                    new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(RutaTicketsInvalidados, json);
            }
            catch { }
        }

        private bool TicketEstaInvalidado(string? folio, out RegistroTicketInvalidado? info)
        {
            info = null;
            if (string.IsNullOrWhiteSpace(folio)) return false;
            return _ticketsInvalidados.TryGetValue(folio.Trim(), out info);
        }

        // =========================================================================
        // CONTROL DE MODO: DEVOLUCIÓN (PANEL DERECHO BLOQUEADO) VS CAMBIO (HABILITADO)
        // =========================================================================
        private void BtnModoSoloDevolucion_Click(object sender, RoutedEventArgs e)
        {
            if (_ticketActual != null && TicketEstaInvalidado(_ticketActual.Folio, out _)) return;
            EstablecerModoOperacion(esCambio: false, enfocarBuscador: false);
        }

        private void BtnModoCambioProducto_Click(object sender, RoutedEventArgs e)
        {
            if (_ticketActual != null && TicketEstaInvalidado(_ticketActual.Folio, out _)) return;

            if (_lineasDevolucion.Count > 0 && !_lineasDevolucion.Any(x => x.Seleccionado))
            {
                _lineasDevolucion[0].Seleccionado = true;
            }
            EstablecerModoOperacion(esCambio: true, enfocarBuscador: true);
        }

        private void EstablecerModoOperacion(bool esCambio, bool enfocarBuscador)
        {
            _modoCambioActivo = esCambio;

            if (!esCambio)
            {
                _lineasNuevas.Clear();
                TxtBuscarProductoCambio.Clear();
                PopupSugerenciasCambio.IsOpen = false;
            }

            // Bloqueo / desbloqueo explícito del panel derecho
            PanelDerechoCambio.IsEnabled = esCambio;
            PanelDerechoCambio.Opacity = esCambio ? 1.0 : 0.58;

            if (esCambio)
            {
                BtnModoCambioProducto.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#145A4C"));
                BtnModoCambioProducto.Foreground = Brushes.White;
                BtnModoSoloDevolucion.Background = Brushes.Transparent;
                BtnModoSoloDevolucion.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#071821"));

                BadgeEstadoPanelCambio.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#D6F2E1"));
                BadgeEstadoPanelCambio.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#8FD1AA"));
                TxtBadgePanelCambio.Text = "✓ CAMBIO ACTIVO";
                TxtBadgePanelCambio.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#166D3B"));

                TxtSubtituloPanelCambio.Text = "Escanea o busca el artículo nuevo que el cliente se llevará.";
                TxtTituloPlaceholderCambio.Text = "Escanea el producto de cambio";
                TxtDescPlaceholderCambio.Text = "Se calculará automáticamente la diferencia a cobrar o devolver";
                BtnProcesarCambio.Content = "Confirmar Cambio";

                if (enfocarBuscador)
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        TxtBuscarProductoCambio.Focus();
                        TxtBuscarProductoCambio.SelectAll();
                    }));
                }
            }
            else
            {
                BtnModoSoloDevolucion.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#145A4C"));
                BtnModoSoloDevolucion.Foreground = Brushes.White;
                BtnModoCambioProducto.Background = Brushes.Transparent;
                BtnModoCambioProducto.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#071821"));

                BadgeEstadoPanelCambio.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E2E8F0"));
                BadgeEstadoPanelCambio.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#94A3B8"));
                TxtBadgePanelCambio.Text = "🔒 BLOQUEADO";
                TxtBadgePanelCambio.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#475569"));

                TxtSubtituloPanelCambio.Text = "Bloqueado en modo Devolución. Presiona 'Cambiar →' para habilitar.";
                TxtTituloPlaceholderCambio.Text = "Sección bloqueada (Modo Devolución)";
                TxtDescPlaceholderCambio.Text = "Haz clic en 'Cambiar →' en un producto para habilitar el intercambio";
                BtnProcesarCambio.Content = "Confirmar Devolución";
            }

            RecalcularTotales();
        }

        // =========================================================================
        // 1. CARGA Y CONSULTA DE TICKETS REALES
        // =========================================================================
        private void CargarDatosIniciales(string? folioInicial)
        {
            _catalogoProductos = (_repoProductos.ObtenerTodosIncluyendoBajas("") ?? new List<Producto>())
                .Where(p => p.Activo)
                .ToList();

            _ventasDisponibles = CargarVentasRealesDesdeHistorial();
            CboVentasRecientes.ItemsSource = _ventasDisponibles;

            if (!string.IsNullOrWhiteSpace(folioInicial))
            {
                TxtBuscarFolioTicket.Text = folioInicial;
                CargarTicketPorFolio(folioInicial);
            }
            else if (_ventasDisponibles.Count > 0)
            {
                CboVentasRecientes.SelectedIndex = 0;
            }

            RecalcularTotales();
        }

        private List<TicketVentaHistorial> CargarVentasRealesDesdeHistorial()
        {
            var resultado = new List<TicketVentaHistorial>();
            try
            {
                if (!File.Exists(RutaHistorialVentas))
                    return resultado;

                var ventasReporte = JsonSerializer.Deserialize<List<VentanaReportes.VentaReporte>>(
                    File.ReadAllText(RutaHistorialVentas));

                if (ventasReporte == null)
                    return resultado;

                foreach (var v in ventasReporte
                    .Where(x => !string.Equals(x.Estado, "Cancelada", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(x => x.FechaHora)
                    .Take(80))
                {
                    var items = new List<ItemVentaHistorial>();
                    foreach (var linea in v.Items)
                    {
                        var prodMatch = _catalogoProductos.FirstOrDefault(p =>
                            string.Equals(p.CodigoBarras, linea.Sku, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(p.Nombre, linea.Producto, StringComparison.OrdinalIgnoreCase));

                        items.Add(new ItemVentaHistorial
                        {
                            ProductoId = prodMatch?.Id ?? 0,
                            Sku = linea.Sku,
                            Nombre = linea.Producto,
                            Cantidad = linea.Cantidad,
                            PrecioUnitario = linea.PrecioUnitario,
                            EsGranel = prodMatch?.EsGranel ?? (linea.Cantidad % 1 != 0)
                        });
                    }

                    bool yaUsado = TicketEstaInvalidado(v.Folio, out _);
                    resultado.Add(new TicketVentaHistorial
                    {
                        Folio = v.Folio,
                        Fecha = v.FechaHora,
                        Cliente = v.Cliente,
                        MetodoPago = v.MetodoPago,
                        YaFueCambiado = yaUsado,
                        Items = items
                    });
                }
            }
            catch { }

            return resultado;
        }

        private void TxtBuscarFolioTicket_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                CargarTicketPorFolio(TxtBuscarFolioTicket.Text.Trim());
            }
        }

        private void BtnBuscarTicket_Click(object sender, RoutedEventArgs e)
        {
            CargarTicketPorFolio(TxtBuscarFolioTicket.Text.Trim());
        }

        private void CboVentasRecientes_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CboVentasRecientes.SelectedItem is TicketVentaHistorial ticket)
            {
                TxtBuscarFolioTicket.Text = ticket.Folio;
                MostrarTicketEnPanel(ticket);
            }
        }

        private void CargarTicketPorFolio(string folio)
        {
            if (string.IsNullOrWhiteSpace(folio))
            {
                MessageBox.Show("Ingresa o escanea el folio del ticket.", "Buscar ticket", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string limpio = folio.Trim().TrimStart('#');
            var encontrado = _ventasDisponibles.FirstOrDefault(v =>
                string.Equals(v.Folio, limpio, StringComparison.OrdinalIgnoreCase) ||
                v.Folio.EndsWith(limpio, StringComparison.OrdinalIgnoreCase));

            if (encontrado == null)
            {
                MessageBox.Show($"No se encontró ningún ticket activo con el folio '{folio}'.",
                    "Ticket no encontrado", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            CboVentasRecientes.SelectedItem = encontrado;
            MostrarTicketEnPanel(encontrado);
        }

        private void MostrarTicketEnPanel(TicketVentaHistorial ticket)
        {
            _ticketActual = ticket;
            _lineasDevolucion.Clear();

            // Siempre regresar al modo Devolución (panel derecho bloqueado) al consultar un ticket
            EstablecerModoOperacion(esCambio: false, enfocarBuscador: false);

            bool invalidado = TicketEstaInvalidado(ticket.Folio, out var regInv);
            bool autoSeleccionar = !invalidado && ticket.Items.Count == 1;

            int idx = 0;
            foreach (var item in ticket.Items)
            {
                _lineasDevolucion.Add(new LineaDevolucionTicket
                {
                    IndiceFila = idx++,
                    ProductoId = item.ProductoId,
                    Sku = item.Sku,
                    NombreProducto = item.Nombre,
                    CantidadOriginal = item.Cantidad,
                    CantidadDevolver = item.Cantidad,
                    PrecioUnitario = item.PrecioUnitario,
                    EsGranel = item.EsGranel,
                    Seleccionado = autoSeleccionar,
                    DestinoIndex = 0
                });
            }

            TxtInfoTicketSeleccionado.Text =
                $"Folio: {ticket.Folio}  •  {ticket.Fecha:dd/MM/yyyy HH:mm}  •  Cliente: {ticket.Cliente}  •  Pago: {ticket.MetodoPago}";

            if (invalidado && regInv != null)
            {
                BannerTicketInvalidado.Visibility = Visibility.Visible;
                TxtDetalleInvalidacion.Text =
                    $"Operación {regInv.FolioOperacion} ({regInv.TipoOperacion}) registrada el {regInv.FechaOperacion:dd/MM/yyyy HH:mm}. No se permiten más cambios.";

                BadgeEstadoTicket.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FAD9D9"));
                BadgeEstadoTicket.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E2A3A3"));
                TxtEstadoTicketBadge.Text = $"⛔ Inválido / Cambio realizado ({regInv.FechaOperacion:dd/MM HH:mm})";
                TxtEstadoTicketBadge.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#A32B2B"));

                IcArticulosTicket.IsEnabled = false;
                BtnMarcarTodoDevolver.IsEnabled = false;
                BtnModoSoloDevolucion.IsEnabled = false;
                BtnModoCambioProducto.IsEnabled = false;
                BtnProcesarCambio.IsEnabled = false;
            }
            else
            {
                BannerTicketInvalidado.Visibility = Visibility.Collapsed;

                BadgeEstadoTicket.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#D6F2E1"));
                BadgeEstadoTicket.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#8FD1AA"));
                TxtEstadoTicketBadge.Text = "✓ Ticket disponible para 1 operación";
                TxtEstadoTicketBadge.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#166D3B"));

                IcArticulosTicket.IsEnabled = true;
                BtnMarcarTodoDevolver.IsEnabled = true;
                BtnModoSoloDevolucion.IsEnabled = true;
                BtnModoCambioProducto.IsEnabled = true;
            }

            RecalcularTotales();
        }

        // =========================================================================
        // 2. CONTROL DE ARTÍCULOS DEL TICKET
        // =========================================================================
        private void TarjetaDevolucion_Click(object sender, MouseButtonEventArgs e)
        {
            if (_ticketActual != null && TicketEstaInvalidado(_ticketActual.Folio, out _)) return;

            if (e.OriginalSource is DependencyObject dep)
            {
                var parent = dep;
                while (parent != null && parent != sender)
                {
                    if (parent is Button || parent is ComboBox || parent is ComboBoxItem)
                        return;
                    parent = VisualTreeHelper.GetParent(parent);
                }
            }

            if (sender is FrameworkElement { DataContext: LineaDevolucionTicket linea })
            {
                linea.Seleccionado = !linea.Seleccionado;
                RecalcularTotales();
            }
        }

        private void BtnMarcarTodoDevolver_Click(object sender, RoutedEventArgs e)
        {
            if (_ticketActual != null && TicketEstaInvalidado(_ticketActual.Folio, out _)) return;

            bool marcar = _lineasDevolucion.Any(x => !x.Seleccionado);
            foreach (var linea in _lineasDevolucion)
                linea.Seleccionado = marcar;

            RecalcularTotales();
        }

        private void BtnAlternarDestino_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: LineaDevolucionTicket linea }) return;
            linea.DestinoIndex = linea.DestinoIndex == 0 ? 1 : 0;
            linea.Seleccionado = true;
            RecalcularTotales();
        }

        private void BtnCambiarPorOtro_Click(object sender, RoutedEventArgs e)
        {
            if (_ticketActual != null && TicketEstaInvalidado(_ticketActual.Folio, out _)) return;
            if (sender is not FrameworkElement { Tag: LineaDevolucionTicket linea }) return;

            linea.Seleccionado = true;
            EstablecerModoOperacion(esCambio: true, enfocarBuscador: true);
        }

        private void BtnRestarCantDev_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: LineaDevolucionTicket linea }) return;
            decimal paso = linea.EsGranel ? 0.25m : 1m;
            if (linea.CantidadDevolver - paso >= paso)
            {
                linea.CantidadDevolver -= paso;
                linea.Seleccionado = true;
                RecalcularTotales();
            }
        }

        private void BtnSumarCantDev_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: LineaDevolucionTicket linea }) return;
            decimal paso = linea.EsGranel ? 0.25m : 1m;
            if (linea.CantidadDevolver + paso <= linea.CantidadOriginal)
            {
                linea.CantidadDevolver += paso;
                linea.Seleccionado = true;
                RecalcularTotales();
            }
        }

        // =========================================================================
        // 3. BUSCADOR Y GESTIÓN DE PRODUCTOS NUEVOS (SOLO EN MODO CAMBIO)
        // =========================================================================
        private void TxtBuscarProductoCambio_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_modoCambioActivo)
            {
                PopupSugerenciasCambio.IsOpen = false;
                return;
            }

            string q = TxtBuscarProductoCambio.Text.Trim();
            if (q.Length < 1)
            {
                PopupSugerenciasCambio.IsOpen = false;
                return;
            }

            var coincidencias = _catalogoProductos
                .Where(p => p.Nombre.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                            p.CodigoBarras.Contains(q, StringComparison.OrdinalIgnoreCase))
                .Take(10)
                .Select(p => new SugerenciaProductoSql(p))
                .ToList();

            LstSugerenciasCambio.ItemsSource = coincidencias;
            PopupSugerenciasCambio.IsOpen = coincidencias.Count > 0;
        }

        private void TxtBuscarProductoCambio_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter || !_modoCambioActivo) return;
            e.Handled = true;

            string q = TxtBuscarProductoCambio.Text.Trim();
            if (string.IsNullOrEmpty(q)) return;

            var exacto = _catalogoProductos.FirstOrDefault(p =>
                string.Equals(p.CodigoBarras, q, StringComparison.OrdinalIgnoreCase));

            if (exacto != null)
            {
                AgregarProductoCambio(exacto);
                TxtBuscarProductoCambio.Clear();
                PopupSugerenciasCambio.IsOpen = false;
            }
            else if (LstSugerenciasCambio.Items.Count > 0 && LstSugerenciasCambio.Items[0] is SugerenciaProductoSql primera)
            {
                AgregarProductoCambio(primera.Producto);
                TxtBuscarProductoCambio.Clear();
                PopupSugerenciasCambio.IsOpen = false;
            }
        }

        private void LstSugerenciasCambio_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_modoCambioActivo) return;
            if (LstSugerenciasCambio.SelectedItem is not SugerenciaProductoSql sel) return;
            AgregarProductoCambio(sel.Producto);
            TxtBuscarProductoCambio.Clear();
            PopupSugerenciasCambio.IsOpen = false;
        }

        private void AgregarProductoCambio(Producto prod)
        {
            var existente = _lineasNuevas.FirstOrDefault(x => x.ProductoId == prod.Id);
            if (existente != null)
            {
                existente.Cantidad += prod.EsGranel ? 0.5m : 1m;
            }
            else
            {
                _lineasNuevas.Add(new LineaProductoNuevo
                {
                    ProductoId = prod.Id,
                    Sku = prod.CodigoBarras,
                    Nombre = prod.Nombre,
                    PrecioUnitario = prod.PrecioVenta,
                    StockDisponible = prod.StockActual,
                    EsGranel = prod.EsGranel,
                    Cantidad = 1m
                });
            }

            RecalcularTotales();
        }

        private void BtnRestarCantNuevo_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: LineaProductoNuevo item }) return;
            decimal paso = item.EsGranel ? 0.25m : 1m;
            if (item.Cantidad - paso > 0)
                item.Cantidad -= paso;
            else
                _lineasNuevas.Remove(item);

            RecalcularTotales();
        }

        private void BtnSumarCantNuevo_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: LineaProductoNuevo item }) return;
            decimal paso = item.EsGranel ? 0.25m : 1m;
            item.Cantidad += paso;
            RecalcularTotales();
        }

        private void BtnQuitarProductoNuevo_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: LineaProductoNuevo item }) return;
            _lineasNuevas.Remove(item);
            RecalcularTotales();
        }

        // =========================================================================
        // 4. BALANCE ECONÓMICO Y APLICACIÓN A SQLITE + CORTE DE CAJA
        // =========================================================================
        private void RecalcularTotales()
        {
            decimal totalDevuelto = _lineasDevolucion
                .Where(x => x.Seleccionado)
                .Sum(x => x.SubtotalDevolver);

            decimal totalNuevo = _modoCambioActivo ? _lineasNuevas.Sum(x => x.Subtotal) : 0m;
            decimal diferencia = totalNuevo - totalDevuelto;

            TxtTotalDevuelto.Text = totalDevuelto.ToString("C2");
            TxtTotalNuevo.Text = totalNuevo.ToString("C2");
            TxtPlaceholderCambio.Visibility = _lineasNuevas.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            bool ticketBloqueado = _ticketActual != null && TicketEstaInvalidado(_ticketActual.Folio, out _);

            if (ticketBloqueado)
            {
                BordeResultadoBalance.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FAD9D9"));
                BordeResultadoBalance.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E2A3A3"));
                TxtEtiquetaBalance.Text = "TICKET INVALIDADO: ";
                TxtMontoBalance.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#A32B2B"));
                TxtMontoBalance.Text = "Ya se realizó un cambio/devolución sobre este folio";
                BtnProcesarCambio.IsEnabled = false;
                return;
            }

            if (totalDevuelto == 0m)
            {
                BordeResultadoBalance.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#EEF4EF"));
                BordeResultadoBalance.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#B7CCB9"));
                TxtEtiquetaBalance.Text = "ESTADO: ";
                TxtMontoBalance.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#475569"));
                TxtMontoBalance.Text = "Selecciona al menos 1 artículo a devolver";
            }
            else if (diferencia > 0)
            {
                BordeResultadoBalance.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#D6F2E1"));
                BordeResultadoBalance.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#8FD1AA"));
                TxtEtiquetaBalance.Text = "CLIENTE PAGA DIFERENCIA: ";
                TxtMontoBalance.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#166D3B"));
                TxtMontoBalance.Text = $"+{diferencia:C2}";
            }
            else if (diferencia < 0)
            {
                BordeResultadoBalance.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FDE6C4"));
                BordeResultadoBalance.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E6B87A"));
                TxtEtiquetaBalance.Text = _modoCambioActivo
                    ? "DEVOLVER CAMBIO AL CLIENTE: "
                    : "REEMBOLSO EN CAJA AL CLIENTE: ";
                TxtMontoBalance.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#9A5208"));
                TxtMontoBalance.Text = $"{Math.Abs(diferencia):C2}";
            }
            else
            {
                BordeResultadoBalance.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E0F2FE"));
                BordeResultadoBalance.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#7DD3FC"));
                TxtEtiquetaBalance.Text = "DIFERENCIA A LIQUIDAR: ";
                TxtMontoBalance.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0369A1"));
                TxtMontoBalance.Text = "$0.00 (Cambio mano a mano)";
            }

            bool listoParaConfirmar = _ticketActual != null &&
                                      _lineasDevolucion.Any(x => x.Seleccionado) &&
                                      (!_modoCambioActivo || _lineasNuevas.Count > 0);

            BtnProcesarCambio.IsEnabled = listoParaConfirmar;
        }

        private void BtnProcesarCambio_Click(object sender, RoutedEventArgs e)
        {
            if (_ticketActual == null) return;

            // 1. Validación estricta: 1 solo cambio por ticket
            if (TicketEstaInvalidado(_ticketActual.Folio, out var regPrevio) && regPrevio != null)
            {
                MessageBox.Show(
                    $"Este ticket ({_ticketActual.Folio}) ya fue utilizado previamente.\n\n" +
                    $"Operación previa: {regPrevio.FolioOperacion} ({regPrevio.TipoOperacion})\n" +
                    $"Fecha y hora: {regPrevio.FechaOperacion:dd/MM/yyyy HH:mm}\n\n" +
                    "Por política del sistema, solo se permite un cambio o devolución por ticket.",
                    "Ticket Inválido / Ya Utilizado", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            var devueltos = _lineasDevolucion.Where(x => x.Seleccionado).ToList();
            if (devueltos.Count == 0)
            {
                MessageBox.Show("Selecciona al menos un artículo del ticket original para devolver.",
                    "Devolución / Cambio", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (_modoCambioActivo && _lineasNuevas.Count == 0)
            {
                MessageBox.Show("Estás en modo Cambio de Producto. Escanea o agrega el producto nuevo que se llevará el cliente, o cambia a '1. Solo Devolución'.",
                    "Falta producto nuevo", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtBuscarProductoCambio.Focus();
                return;
            }

            // 2. Validar stock suficiente en SQLite para productos nuevos
            if (_modoCambioActivo)
            {
                foreach (var nuevo in _lineasNuevas)
                {
                    var prodBd = _catalogoProductos.FirstOrDefault(p => p.Id == nuevo.ProductoId);
                    if (prodBd != null && prodBd.StockActual < nuevo.Cantidad)
                    {
                        MessageBox.Show($"Stock insuficiente para '{nuevo.Nombre}'. Disponible en inventario: {prodBd.StockActual:0.###}.",
                            "Stock insuficiente", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                }
            }

            string tipoOperacion = _modoCambioActivo ? "Cambio de Producto" : "Devolución";
            if (!AutorizacionAdminService.SolicitarAutorizacion(this,
                    $"Autoriza {tipoOperacion.ToLowerInvariant()} sobre el ticket {_ticketActual.Folio} (quedará invalidado tras confirmar)."))
                return;

            int usuarioId = SesionActual.UsuarioActivo?.Id ?? 1;
            string folioOperacion = $"{(_modoCambioActivo ? "CMB" : "DEV")}-{DateTime.Now:yyyyMMdd}-{new Random().Next(1000, 9999)}";
            DateTime ahora = DateTime.Now;

            // 3. Actualizar SQLite: sumar al stock si está en buen estado, o enviar a merma si está dañado
            foreach (var dev in devueltos)
            {
                var prodBd = _catalogoProductos.FirstOrDefault(p =>
                    p.Id == dev.ProductoId ||
                    string.Equals(p.CodigoBarras, dev.Sku, StringComparison.OrdinalIgnoreCase));

                if (prodBd == null) continue;

                if (dev.DestinoIndex == 0)
                {
                    _repoMovimientos.RegistrarIngresoMercancia(
                        productoId: prodBd.Id,
                        cantidad: dev.CantidadDevolver,
                        costoUnitario: prodBd.CostoPromedio,
                        usuarioId: usuarioId,
                        referenciaDocumento: $"{folioOperacion} (Reingreso de {_ticketActual.Folio})",
                        proveedorNombre: "Devolución Cliente",
                        codigoLote: string.Empty,
                        fechaCaducidad: null);
                }
                else
                {
                    SincronizacionPosService.RegistrarMermaProducto(
                        producto: prodBd,
                        cantidad: dev.CantidadDevolver,
                        motivo: $"Devolución dañada de ticket {_ticketActual.Folio}",
                        usuarioId: usuarioId);
                }
            }

            // 4. Descontar de SQLite los productos nuevos entregados al cliente
            if (_modoCambioActivo)
            {
                foreach (var nuevo in _lineasNuevas)
                {
                    _repoMovimientos.RevertirStockPorCancelacionCompra(nuevo.ProductoId, nuevo.Cantidad);
                }
            }

            // 5. Calcular diferencia y afectar Corte de Caja activo
            decimal totalDevuelto = devueltos.Sum(x => x.SubtotalDevolver);
            decimal totalNuevo = _modoCambioActivo ? _lineasNuevas.Sum(x => x.Subtotal) : 0m;
            decimal diferencia = totalNuevo - totalDevuelto;
            string metodo = (CboMetodoDiferencia.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Efectivo";

            string resumenArticulos = $"{string.Join(", ", devueltos.Select(d => $"{d.CantidadDevolver:0.##}x {d.NombreProducto}"))}" +
                                      (_modoCambioActivo
                                          ? $" -> {string.Join(", ", _lineasNuevas.Select(n => $"{n.Cantidad:0.##}x {n.Nombre}"))}"
                                          : " (Reembolso)");

            SincronizacionPosService.RegistrarDevolucionOCambioEnTurno(
                folioOperacion,
                _ticketActual.Folio,
                diferencia,
                metodo,
                resumenArticulos);

            // 6. Invalidar permanentemente el ticket original
            var regInvalidado = new RegistroTicketInvalidado
            {
                FolioTicketOriginal = _ticketActual.Folio,
                FolioOperacion = folioOperacion,
                TipoOperacion = tipoOperacion,
                FechaOperacion = ahora,
                TotalDevuelto = totalDevuelto,
                TotalNuevo = totalNuevo,
                DiferenciaNeta = diferencia,
                MetodoPago = metodo,
                Resumen = resumenArticulos
            };
            GuardarTicketInvalidado(regInvalidado);
            _ticketActual.YaFueCambiado = true;

            // 7. Sincronizar inventario global y generar comprobante
            SincronizacionPosService.NotificarInventarioActualizado();
            ImprimirComprobanteOperacion(regInvalidado, devueltos, _modoCambioActivo ? _lineasNuevas.ToList() : new List<LineaProductoNuevo>());

            ResultadoOperacion = new ResultadoDevolucionCambio
            {
                FolioCambio = folioOperacion,
                FolioTicketOriginal = _ticketActual.Folio,
                TotalDevuelto = totalDevuelto,
                TotalNuevo = totalNuevo,
                DiferenciaNeta = diferencia,
                MetodoPagoDiferencia = metodo,
                Fecha = ahora
            };

            string resumenMensaje = diferencia switch
            {
                > 0 => $"Diferencia cobrada al cliente ({metodo}): +{diferencia:C2} (sumada al Corte de Caja).",
                < 0 => $"Importe devuelto al cliente ({metodo}): -{Math.Abs(diferencia):C2} (descontado del Corte de Caja).",
                _ => "Intercambio mano a mano ($0.00). Inventario actualizado."
            };

            MessageBox.Show(
                $"{tipoOperacion} registrada correctamente.\n\n" +
                $"Comprobante: {folioOperacion}\n" +
                $"Ticket original: {_ticketActual.Folio} (INVALIDADO para futuros cambios)\n" +
                $"{resumenMensaje}",
                "Operación completada", MessageBoxButton.OK, MessageBoxImage.Information);

            DialogResult = true;
            Close();
        }

        private static void ImprimirComprobanteOperacion(
            RegistroTicketInvalidado reg,
            List<LineaDevolucionTicket> devueltos,
            List<LineaProductoNuevo> nuevos)
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("==========================================");
                sb.AppendLine("     MiPOS - COMPROBANTE DE POSTVENTA     ");
                sb.AppendLine($"        {reg.TipoOperacion.ToUpperInvariant()}");
                sb.AppendLine("==========================================");
                sb.AppendLine($"Folio Op.   : {reg.FolioOperacion}");
                sb.AppendLine($"Ticket Orig.: {reg.FolioTicketOriginal} (INVALIDADO)");
                sb.AppendLine($"Fecha       : {reg.FechaOperacion:dd/MM/yyyy HH:mm}");
                sb.AppendLine("------------------------------------------");
                sb.AppendLine("ARTÍCULOS DEVUELTOS:");
                foreach (var d in devueltos)
                {
                    string est = d.DestinoIndex == 0 ? "Stock" : "Merma";
                    sb.AppendLine($" {d.CantidadDevolver:0.##}x {d.NombreProducto} [{est}] {d.SubtotalDevolver,10:C2}");
                }
                if (nuevos.Count > 0)
                {
                    sb.AppendLine("------------------------------------------");
                    sb.AppendLine("ARTÍCULOS ENTREGADOS (CAMBIO):");
                    foreach (var n in nuevos)
                    {
                        sb.AppendLine($" {n.Cantidad:0.##}x {n.Nombre} {n.Subtotal,12:C2}");
                    }
                }
                sb.AppendLine("------------------------------------------");
                sb.AppendLine($"Saldo devuelto : {reg.TotalDevuelto,18:C2}");
                sb.AppendLine($"Total cambio   : {reg.TotalNuevo,18:C2}");
                sb.AppendLine($"Diferencia neta: {reg.DiferenciaNeta,18:C2}");
                sb.AppendLine($"Método         : {reg.MetodoPago}");
                sb.AppendLine("==========================================");

                PrintQueue? colaDefault = LocalPrintServer.GetDefaultPrintQueue();
                if (colaDefault == null || colaDefault.IsOffline) return;

                var doc = new FlowDocument
                {
                    PageWidth = 290,
                    PagePadding = new Thickness(8),
                    ColumnWidth = 274,
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 10
                };
                doc.Blocks.Add(new Paragraph(new Run(sb.ToString())) { Margin = new Thickness(0), LineHeight = 13 });

                var pd = new PrintDialog { PrintQueue = colaDefault };
                pd.PrintDocument(((IDocumentPaginatorSource)doc).DocumentPaginator, $"Comprobante_{reg.FolioOperacion}");
            }
            catch { }
        }

        private void BtnCerrar_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        // =========================================================================
        // MODELOS DE APOYO
        // =========================================================================
        public sealed class RegistroTicketInvalidado
        {
            public string FolioTicketOriginal { get; set; } = string.Empty;
            public string FolioOperacion { get; set; } = string.Empty;
            public string TipoOperacion { get; set; } = string.Empty;
            public DateTime FechaOperacion { get; set; }
            public decimal TotalDevuelto { get; set; }
            public decimal TotalNuevo { get; set; }
            public decimal DiferenciaNeta { get; set; }
            public string MetodoPago { get; set; } = "Efectivo";
            public string Resumen { get; set; } = string.Empty;
        }

        public sealed class TicketVentaHistorial
        {
            public string Folio { get; set; } = string.Empty;
            public DateTime Fecha { get; set; }
            public string Cliente { get; set; } = "Público General";
            public string MetodoPago { get; set; } = "Efectivo";
            public bool YaFueCambiado { get; set; }
            public List<ItemVentaHistorial> Items { get; set; } = new();
            public decimal Total => Items.Sum(i => i.Cantidad * i.PrecioUnitario);
            public string ResumenSelector =>
                $"{(YaFueCambiado ? "[INVÁLIDO] " : "")}{Folio}  |  {Fecha:dd/MM HH:mm}  |  {Cliente}  |  {Total:C2}";
        }

        public sealed class ItemVentaHistorial
        {
            public int ProductoId { get; set; }
            public string Sku { get; set; } = string.Empty;
            public string Nombre { get; set; } = string.Empty;
            public decimal Cantidad { get; set; }
            public decimal PrecioUnitario { get; set; }
            public bool EsGranel { get; set; }
        }

        public sealed class LineaDevolucionTicket : INotifyPropertyChanged
        {
            public int IndiceFila { get; set; }
            public int ProductoId { get; set; }
            public string Sku { get; set; } = string.Empty;
            public string NombreProducto { get; set; } = string.Empty;
            public decimal CantidadOriginal { get; set; }
            public decimal PrecioUnitario { get; set; }
            public bool EsGranel { get; set; }

            public string FondoFila => IndiceFila % 2 == 0 ? "#F7FAF7" : "#EEF4EF";

            private bool _seleccionado;
            public bool Seleccionado
            {
                get => _seleccionado;
                set { _seleccionado = value; OnPropertyChanged(); }
            }

            private decimal _cantidadDevolver;
            public decimal CantidadDevolver
            {
                get => _cantidadDevolver;
                set
                {
                    _cantidadDevolver = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(CantidadDevolverTexto));
                    OnPropertyChanged(nameof(SubtotalDevolver));
                }
            }

            private int _destinoIndex;
            public int DestinoIndex
            {
                get => _destinoIndex;
                set
                {
                    _destinoIndex = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(EsDanadoMerma));
                }
            }

            public bool EsDanadoMerma => DestinoIndex == 1;

            public string CantidadDevolverTexto => EsGranel
                ? CantidadDevolver.ToString("0.###", CultureInfo.InvariantCulture)
                : CantidadDevolver.ToString("0.##", CultureInfo.InvariantCulture);

            public decimal SubtotalDevolver => CantidadDevolver * PrecioUnitario;

            public string SkuTexto => $"SKU: {Sku}";
            public string CompradoCantidadTexto => $"Comprado: {CantidadOriginal:0.##} uds";
            public string PrecioUnitarioTexto => $"{PrecioUnitario:C2} c/u";

            public event PropertyChangedEventHandler? PropertyChanged;
            private void OnPropertyChanged([CallerMemberName] string? prop = null) =>
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
        }

        public sealed class LineaProductoNuevo : INotifyPropertyChanged
        {
            public int ProductoId { get; set; }
            public string Sku { get; set; } = string.Empty;
            public string Nombre { get; set; } = string.Empty;
            public decimal PrecioUnitario { get; set; }
            public decimal StockDisponible { get; set; }
            public bool EsGranel { get; set; }

            private decimal _cantidad;
            public decimal Cantidad
            {
                get => _cantidad;
                set
                {
                    _cantidad = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(CantidadTexto));
                    OnPropertyChanged(nameof(Subtotal));
                    OnPropertyChanged(nameof(SubtotalTexto));
                }
            }

            public string CantidadTexto => EsGranel
                ? Cantidad.ToString("0.###", CultureInfo.InvariantCulture)
                : Cantidad.ToString("0.##", CultureInfo.InvariantCulture);

            public decimal Subtotal => Cantidad * PrecioUnitario;
            public string SubtotalTexto => Subtotal.ToString("C2");
            public string Subtitulo => $"SKU: {Sku}  •  {PrecioUnitario:C2} c/u  •  Stock: {StockDisponible:0.##}";

            public event PropertyChangedEventHandler? PropertyChanged;
            private void OnPropertyChanged([CallerMemberName] string? prop = null) =>
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
        }

        private sealed class SugerenciaProductoSql
        {
            public Producto Producto { get; }
            public SugerenciaProductoSql(Producto p) => Producto = p;
            public string Nombre => Producto.Nombre;
            public string Subtitulo => $"SKU: {Producto.CodigoBarras} • Stock: {Producto.StockActual:0.##}";
            public string PrecioTexto => Producto.PrecioVenta.ToString("C2");
        }

        public sealed class ResultadoDevolucionCambio
        {
            public string FolioCambio { get; set; } = string.Empty;
            public string FolioTicketOriginal { get; set; } = string.Empty;
            public decimal TotalDevuelto { get; set; }
            public decimal TotalNuevo { get; set; }
            public decimal DiferenciaNeta { get; set; }
            public string MetodoPagoDiferencia { get; set; } = "Efectivo";
            public DateTime Fecha { get; set; }
        }
    }
}
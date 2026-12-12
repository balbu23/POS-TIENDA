using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MiPOS.Datos;
using MiPOS.Modelos;
using MiPOS.Servicios;

namespace MiPOS.Vistas
{
    public partial class VentanaCobro : Window
    {
        private readonly decimal _totalVenta;
        private readonly List<object> _articulosVenta;
        private string _folioTicket;

        private readonly RepositorioCuentasYEnvases _repoCuentas = new();
        private List<ClienteFiadoItem> _clientesRegistrados = new();
        private readonly List<FilaPago> _filasPagos = new();

        public List<PagoVenta> PagosAplicados { get; } = new();
        public decimal CambioCalculado { get; private set; }
        public Cliente? ClienteFiadoSeleccionado { get; private set; }
        public bool EsVentaFiada { get; private set; }
        public decimal MontoFiado { get; private set; }

        private static readonly string RutaBitacoraCuentas = Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "Data", "bitacora_cuentas_envases.json");

        /// <summary>
        /// Constructor compatible con llamadas existentes: new VentanaCobro(totalVenta).
        /// Opcionalmente acepta la lista de artículos y folio para enriquecer el ticket de WhatsApp en Fiado.
        /// </summary>
        public VentanaCobro(decimal totalVenta, IEnumerable<object>? articulosVenta = null, string? folioTicket = null)
        {
            InitializeComponent();

            _totalVenta = Math.Round(totalVenta, 2);
            _articulosVenta = articulosVenta?.ToList() ?? new List<object>();
            _folioTicket = string.IsNullOrWhiteSpace(folioTicket)
                ? $"T-{DateTime.Now:HHmmss}"
                : folioTicket;

            TxtTotalPagar.Text = _totalVenta.ToString("C2");
            TxtMontoPago.Text = _totalVenta.ToString("0.00", CultureInfo.InvariantCulture);

            CargarClientesFiado();
            ActualizarEstadoCobro();

            Loaded += (_, _) =>
            {
                BloquearVentanaPrincipal(true);
                TxtMontoPago.Focus();
                TxtMontoPago.SelectAll();
            };

            Closed += (_, _) => BloquearVentanaPrincipal(false);
        }

        // =========================================================================
        // 1. BLOQUEO DE SOLO LECTURA EN LA VENTA PRINCIPAL DETRÁS DEL MODAL
        // =========================================================================
        private void BloquearVentanaPrincipal(bool bloquear)
        {
            if (Owner == null) return;

            if (Owner.Content is UIElement contenidoRaiz)
                contenidoRaiz.IsEnabled = !bloquear;

            foreach (var grid in BuscarControlesVisuales<DataGrid>(Owner))
                grid.IsReadOnly = true;
        }

        private static IEnumerable<T> BuscarControlesVisuales<T>(DependencyObject padre) where T : DependencyObject
        {
            int count = VisualTreeHelper.GetChildrenCount(padre);
            for (int i = 0; i < count; i++)
            {
                var hijo = VisualTreeHelper.GetChild(padre, i);
                if (hijo is T encontrado)
                    yield return encontrado;

                foreach (var nieto in BuscarControlesVisuales<T>(hijo))
                    yield return nieto;
            }
        }

        // =========================================================================
        // 2. CAMBIO DE MÉTODO DE PAGO Y CONTROLES DINÁMICOS
        // =========================================================================
        private string MetodoSeleccionadoActual
        {
            get
            {
                if (RbMetodoTarjeta?.IsChecked == true) return "Tarjeta";
                if (RbMetodoTransferencia?.IsChecked == true) return "Transferencia";
                if (RbMetodoFiado?.IsChecked == true) return "Fiado";
                return "Efectivo";
            }
        }

        private void MetodoPago_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;

            string metodo = MetodoSeleccionadoActual;
            bool esFiado = metodo == "Fiado";

            PanelPagoNormal.Visibility = esFiado ? Visibility.Collapsed : Visibility.Visible;
            PanelFiado.Visibility = esFiado ? Visibility.Visible : Visibility.Collapsed;

            PanelBotonesRapidosEfectivo.Visibility = metodo == "Efectivo" ? Visibility.Visible : Visibility.Collapsed;
            PanelCamposTarjeta.Visibility = metodo == "Tarjeta" ? Visibility.Visible : Visibility.Collapsed;
            PanelCampoTransferencia.Visibility = metodo == "Transferencia" ? Visibility.Visible : Visibility.Collapsed;

            TxtEtiquetaMonto.Text = metodo switch
            {
                "Efectivo" => "Efectivo recibido ($) *:",
                "Tarjeta" => "Monto voucher ($) *:",
                "Transferencia" => "Monto transferido ($) *:",
                _ => "Monto ($) *:"
            };

            decimal restante = Math.Max(0m, _totalVenta - SumaPagosAgregados());
            TxtMontoPago.Text = restante.ToString("0.00", CultureInfo.InvariantCulture);

            if (esFiado)
            {
                ActualizarPanelFiado();
                TxtBuscarClienteFiado.Focus();
            }
            else if (metodo == "Tarjeta")
            {
                TxtNumAutorizacion.Focus();
            }
            else
            {
                TxtMontoPago.Focus();
                TxtMontoPago.SelectAll();
            }

            ActualizarEstadoCobro();
        }

        private void BtnBilleteRapido_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: string tag }) return;

            decimal restante = Math.Max(0m, _totalVenta - SumaPagosAgregados());
            if (tag == "EXACTO")
            {
                TxtMontoPago.Text = restante.ToString("0.00", CultureInfo.InvariantCulture);
            }
            else if (decimal.TryParse(tag, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal billete))
            {
                TxtMontoPago.Text = billete.ToString("0.00", CultureInfo.InvariantCulture);
            }

            TxtMontoPago.Focus();
            TxtMontoPago.SelectAll();
        }

        private void TxtMontoPago_TextChanged(object sender, TextChangedEventArgs e) => ActualizarEstadoCobro();
        private void CamposTarjeta_Changed(object sender, EventArgs e) => ActualizarEstadoCobro();

        // =========================================================================
        // 3. PAGOS PARCIALES / MÚLTIPLES (EFECTIVO, TARJETA, TRANSFERENCIA)
        // =========================================================================
        private void BtnAgregarPago_Click(object sender, RoutedEventArgs e) => IntentarAgregarPagoActual(desdeEnter: false);

        private bool IntentarAgregarPagoActual(bool desdeEnter)
        {
            if (MetodoSeleccionadoActual == "Fiado")
                return false;

            if (!LeerDecimal(TxtMontoPago.Text, out decimal monto) || monto <= 0m)
            {
                MessageBox.Show("Ingresa un monto válido mayor a $0.00.", "Cobro", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtMontoPago.Focus();
                TxtMontoPago.SelectAll();
                return false;
            }

            string metodo = MetodoSeleccionadoActual;
            string referencia = string.Empty;

            if (metodo == "Tarjeta")
            {
                string tipoTarjeta = (CboTipoTarjeta.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "";
                string numAut = TxtNumAutorizacion.Text.Trim();

                if (string.IsNullOrWhiteSpace(tipoTarjeta) || string.IsNullOrWhiteSpace(numAut))
                {
                    MessageBox.Show("Para pagos con tarjeta debes seleccionar el Tipo (Débito/Crédito) e ingresar el Número de autorización.",
                        "Datos de tarjeta requeridos", MessageBoxButton.OK, MessageBoxImage.Warning);
                    TxtNumAutorizacion.Focus();
                    return false;
                }

                referencia = $"{tipoTarjeta} - Aut: {numAut}";
            }
            else if (metodo == "Transferencia")
            {
                referencia = TxtRefTransferencia.Text.Trim();
            }

            decimal restanteAntes = Math.Max(0m, _totalVenta - SumaPagosAgregados());
            if (metodo != "Efectivo" && monto > restanteAntes && restanteAntes > 0m)
            {
                MessageBox.Show($"El pago con {metodo} ({monto:C2}) no puede exceder el saldo faltante ({restanteAntes:C2}).",
                    "Monto excedido", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtMontoPago.Text = restanteAntes.ToString("0.00", CultureInfo.InvariantCulture);
                TxtMontoPago.Focus();
                TxtMontoPago.SelectAll();
                return false;
            }

            var pago = new PagoVenta
            {
                MetodoPago = metodo,
                Monto = monto,
                Referencia = referencia
            };

            PagosAplicados.Add(pago);
            _filasPagos.Add(new FilaPago(pago));
            RefrescarTablaPagos();

            TxtNumAutorizacion.Clear();
            TxtRefTransferencia.Clear();

            decimal faltanteNuevo = Math.Max(0m, _totalVenta - SumaPagosAgregados());
            TxtMontoPago.Text = faltanteNuevo > 0m ? faltanteNuevo.ToString("0.00", CultureInfo.InvariantCulture) : "0.00";

            ActualizarEstadoCobro();

            if (!desdeEnter && faltanteNuevo > 0m)
            {
                TxtMontoPago.Focus();
                TxtMontoPago.SelectAll();
            }

            return true;
        }

        private void BtnQuitarPagoFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: FilaPago fila }) return;

            PagosAplicados.Remove(fila.Pago);
            _filasPagos.Remove(fila);
            RefrescarTablaPagos();

            decimal faltante = Math.Max(0m, _totalVenta - SumaPagosAgregados());
            TxtMontoPago.Text = faltante.ToString("0.00", CultureInfo.InvariantCulture);
            ActualizarEstadoCobro();
        }

        private void RefrescarTablaPagos()
        {
            GridPagos.ItemsSource = null;
            GridPagos.ItemsSource = _filasPagos;
            PanelSinPagosHint.Visibility = _filasPagos.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private decimal SumaPagosAgregados() => PagosAplicados.Sum(p => p.Monto);

        // =========================================================================
        // 4. MODALIDAD FIADO (CRÉDITO A CLIENTE REGISTRADO Y WHATSAPP)
        // =========================================================================
        private void CargarClientesFiado()
        {
            var lista = _repoCuentas.ObtenerClientes() ?? new List<Cliente>();
            _clientesRegistrados = lista.Select(c => new ClienteFiadoItem(c)).ToList();
            CboClienteFiado.ItemsSource = _clientesRegistrados;
            if (_clientesRegistrados.Count > 0)
                CboClienteFiado.SelectedIndex = 0;
        }

        private void TxtBuscarClienteFiado_TextChanged(object sender, TextChangedEventArgs e)
        {
            string q = (TxtBuscarClienteFiado.Text ?? string.Empty).Trim().ToLowerInvariant();
            var filtrados = string.IsNullOrEmpty(q)
                ? _clientesRegistrados
                : _clientesRegistrados.Where(c =>
                    c.Entidad.Nombre.ToLowerInvariant().Contains(q) ||
                    (c.Entidad.Telefono?.ToLowerInvariant().Contains(q) ?? false)).ToList();

            CboClienteFiado.ItemsSource = filtrados;
            if (filtrados.Count > 0)
                CboClienteFiado.SelectedIndex = 0;

            ActualizarPanelFiado();
            ActualizarEstadoCobro();
        }

        private void CboClienteFiado_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ActualizarPanelFiado();
            ActualizarEstadoCobro();
        }

        private void ActualizarPanelFiado()
        {
            if (PanelFiado == null || PanelFiado.Visibility != Visibility.Visible) return;

            decimal montoAFinanciar = Math.Max(0m, _totalVenta - SumaPagosAgregados());

            if (CboClienteFiado.SelectedItem is ClienteFiadoItem item)
            {
                var cli = item.Entidad;
                decimal nuevoSaldo = cli.SaldoActual + montoAFinanciar;
                bool excede = cli.LimiteCredito > 0m && montoAFinanciar > cli.CreditoDisponible;

                TxtCliSaldoActual.Text = $"Saldo actual: {cli.SaldoActual:C2}";
                TxtCliDisponible.Text = $"Disponible: {cli.CreditoDisponible:C2}";
                TxtCliNuevoSaldo.Text = $"Nuevo saldo: {nuevoSaldo:C2}";

                TxtAlertaCredito.Visibility = excede ? Visibility.Visible : Visibility.Collapsed;
                TxtTelefonoWhatsApp.Text = string.IsNullOrWhiteSpace(cli.Telefono)
                    ? "Tel: Sin teléfono registrado"
                    : $"Tel: {cli.Telefono}";
            }
            else
            {
                TxtCliSaldoActual.Text = "Saldo actual: $0.00";
                TxtCliDisponible.Text = "Disponible: $0.00";
                TxtCliNuevoSaldo.Text = "Nuevo saldo: $0.00";
                TxtAlertaCredito.Visibility = Visibility.Collapsed;
                TxtTelefonoWhatsApp.Text = "Tel: Selecciona un cliente";
            }
        }

        // =========================================================================
        // 5. CÁLCULO DE FALTANTE, CAMBIO Y HABILITACIÓN DE "CONFIRMAR COBRO"
        // =========================================================================
        private void ActualizarEstadoCobro()
        {
            if (!IsLoaded) return;

            decimal yaAgregado = SumaPagosAgregados();
            decimal restanteTrasAgregados = Math.Max(0m, _totalVenta - yaAgregado);
            string metodo = MetodoSeleccionadoActual;

            if (metodo == "Fiado")
            {
                decimal montoFiado = restanteTrasAgregados;
                bool clienteValido = false;

                if (CboClienteFiado.SelectedItem is ClienteFiadoItem item)
                {
                    bool dentroLimite = item.Entidad.LimiteCredito <= 0m || montoFiado <= item.Entidad.CreditoDisponible;
                    clienteValido = dentroLimite;
                }

                CambioCalculado = 0m;
                TxtCambio.Text = "$0.00";

                if (clienteValido)
                {
                    TxtFaltante.Text = "Fiado ($0.00)";
                    TxtFaltante.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#145A4C"));
                    BorderKpiFaltante.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#A9E5D1"));
                    BorderKpiFaltante.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1E9B83"));
                }
                else
                {
                    TxtFaltante.Text = montoFiado.ToString("C2");
                    TxtFaltante.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#A32B2B"));
                    BorderKpiFaltante.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FAD9D9"));
                    BorderKpiFaltante.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E2A3A3"));
                }

                BtnConfirmar.IsEnabled = clienteValido;
                return;
            }

            // Evalúa pagos ya agregados + el monto capturado actualmente en TxtMontoPago
            LeerDecimal(TxtMontoPago.Text, out decimal montoInput);
            bool datosTarjetaValidos = metodo != "Tarjeta" ||
                                       (montoInput <= 0m || !string.IsNullOrWhiteSpace(TxtNumAutorizacion.Text));

            decimal totalSimulado = yaAgregado + Math.Max(0m, montoInput);
            decimal faltante = Math.Max(0m, _totalVenta - totalSimulado);

            decimal efectivoTotal = PagosAplicados.Where(p => p.MetodoPago == "Efectivo").Sum(p => p.Monto)
                                    + (metodo == "Efectivo" ? Math.Max(0m, montoInput) : 0m);

            CambioCalculado = (efectivoTotal > 0m && totalSimulado > _totalVenta)
                ? Math.Min(efectivoTotal, totalSimulado - _totalVenta)
                : 0m;

            TxtCambio.Text = CambioCalculado.ToString("C2");

            if (faltante == 0m)
            {
                TxtFaltante.Text = "$0.00 (Cubierto)";
                TxtFaltante.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#145A4C"));
                BorderKpiFaltante.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#A9E5D1"));
                BorderKpiFaltante.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1E9B83"));
            }
            else
            {
                TxtFaltante.Text = faltante.ToString("C2");
                TxtFaltante.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#A32B2B"));
                BorderKpiFaltante.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FAD9D9"));
                BorderKpiFaltante.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E2A3A3"));
            }

            // Habilita Confirmar cobro solo si Faltante == $0.00 y los datos obligatorios del método actual son válidos
            BtnConfirmar.IsEnabled = faltante == 0m && datosTarjetaValidos;
            BtnAgregarPago.IsEnabled = montoInput > 0m && datosTarjetaValidos && restanteTrasAgregados > 0m;
        }

        // =========================================================================
        // 6. ATAJOS DE TECLADO (ESC / ENTER) Y CONFIRMACIÓN DE COBRO
        // =========================================================================
        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                BtnCancelar_Click(sender, e);
            }
        }

        private void TxtMontoPago_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;

            // Si ya cubre el total y Confirmar está habilitado, confirma directo; si es pago parcial, lo agrega a la lista
            if (BtnConfirmar.IsEnabled)
            {
                ConfirmarCobro();
            }
            else
            {
                IntentarAgregarPagoActual(desdeEnter: true);
            }
        }

        private void BtnConfirmar_Click(object sender, RoutedEventArgs e) => ConfirmarCobro();

        private void ConfirmarCobro()
        {
            if (!BtnConfirmar.IsEnabled) return;

            string metodo = MetodoSeleccionadoActual;

            if (metodo == "Fiado")
            {
                if (CboClienteFiado.SelectedItem is not ClienteFiadoItem item)
                {
                    MessageBox.Show("Selecciona un cliente válido para registrar la venta a crédito (Fiado).",
                        "Fiado", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var cliente = item.Entidad;
                decimal montoCargoFiado = Math.Max(0m, _totalVenta - SumaPagosAgregados());

                if (cliente.LimiteCredito > 0m && montoCargoFiado > cliente.CreditoDisponible)
                {
                    MessageBox.Show($"El monto ({montoCargoFiado:C2}) supera el crédito disponible de '{cliente.Nombre}' ({cliente.CreditoDisponible:C2}).",
                        "Límite excedido", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                if (montoCargoFiado > 0m)
                {
                    PagosAplicados.Add(new PagoVenta
                    {
                        MetodoPago = "Fiado",
                        Monto = montoCargoFiado,
                        Referencia = $"Cliente: {cliente.Nombre}"
                    });
                }

                ClienteFiadoSeleccionado = cliente;
                EsVentaFiada = true;
                MontoFiado = montoCargoFiado;

                DialogResult = true;
                Close();
                return;
            }

            // Si queda un monto pendiente en TxtMontoPago sin agregar a la lista, lo aplica ahora
            decimal restante = Math.Max(0m, _totalVenta - SumaPagosAgregados());
            if (restante > 0m)
            {
                if (!IntentarAgregarPagoActual(desdeEnter: true))
                    return;
            }

            ActualizarEstadoCobro();
            if (SumaPagosAgregados() < _totalVenta)
            {
                MessageBox.Show("El monto pagado aún no cubre el total de la venta.",
                    "Cobro incompleto", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            DialogResult = true;
            Close();
        }

        public void ConfirmarVentaFiadaRegistrada(string folio)
        {
            if (!EsVentaFiada || ClienteFiadoSeleccionado == null || MontoFiado <= 0m)
                return;

            if (!string.IsNullOrWhiteSpace(folio))
                _folioTicket = folio;

            ClienteFiadoSeleccionado.SaldoActual += MontoFiado;
            bool bitacoraGuardada = RegistrarEnBitacoraCliente(
                ClienteFiadoSeleccionado.Id,
                _folioTicket,
                ConstruirResumenConceptoTicket(),
                MontoFiado,
                ClienteFiadoSeleccionado.SaldoActual);

            if (!bitacoraGuardada)
            {
                MessageBox.Show("La venta y el cargo quedaron registrados en la base de datos, pero no se pudo actualizar el historial local del cliente.",
                    "Historial de fiado", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            if (ChkEnviarWhatsApp.IsChecked == true)
                EnviarTicketWhatsApp(ClienteFiadoSeleccionado, MontoFiado, ClienteFiadoSeleccionado.SaldoActual);
        }

        private void BtnCancelar_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        // =========================================================================
        // 7. INTEGRACIÓN ESTADO DE CUENTA Y TICKET POR WHATSAPP (WA.ME)
        // =========================================================================
        private string ConstruirResumenConceptoTicket()
        {
            if (_articulosVenta.Count == 0)
                return $"Ticket fiado {_folioTicket}";

            var partes = new List<string>();
            foreach (var art in _articulosVenta.Take(5))
            {
                string nombre = LeerPropiedad<string>(art, "NombreProducto")
                                ?? LeerPropiedad<string>(art, "Nombre")
                                ?? LeerPropiedad<string>(art, "Descripcion")
                                ?? "Artículo";
                decimal cant = LeerPropiedad<decimal?>(art, "Cantidad") ?? 1m;
                partes.Add($"{cant:0.##}x {nombre}");
            }

            string resumen = string.Join(", ", partes);
            if (_articulosVenta.Count > 5)
                resumen += $" (+{_articulosVenta.Count - 5} más)";

            return $"Ticket {_folioTicket}: {resumen}";
        }

        private static bool RegistrarEnBitacoraCliente(int clienteId, string folio, string concepto, decimal cargo, decimal saldoResultante)
        {
            try
            {
                string? dir = Path.GetDirectoryName(RutaBitacoraCuentas);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                BitacoraCuentasLocal bitacora = new();
                if (File.Exists(RutaBitacoraCuentas))
                {
                    bitacora = JsonSerializer.Deserialize<BitacoraCuentasLocal>(File.ReadAllText(RutaBitacoraCuentas))
                               ?? new BitacoraCuentasLocal();
                }

                bitacora.MovimientosClientes.Add(new MovimientoClienteLocal
                {
                    ClienteId = clienteId,
                    Fecha = DateTime.Now,
                    Folio = folio,
                    Concepto = concepto,
                    Cargo = cargo,
                    Abono = 0m,
                    SaldoResultante = saldoResultante
                });

                string json = JsonSerializer.Serialize(bitacora, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(RutaBitacoraCuentas, json);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return false;
            }
        }

        private void EnviarTicketWhatsApp(Cliente cliente, decimal montoCargado, decimal nuevoSaldoTotal)
        {
            string digitos = new string((cliente.Telefono ?? string.Empty).Where(char.IsDigit).ToArray());
            if (digitos.Length == 10)
            {
                digitos = "52" + digitos;
            }
            else if (digitos.Length != 12 || !digitos.StartsWith("52", StringComparison.Ordinal))
            {
                MessageBox.Show($"La venta se cargó a la cuenta de '{cliente.Nombre}', pero el teléfono no tiene un formato mexicano válido para WhatsApp.",
                    "WhatsApp", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var sb = new StringBuilder();
            sb.AppendLine("*COMPROBANTE DE COMPRA A CRÉDITO (FIADO)*");
            sb.AppendLine($"Cliente: *{cliente.Nombre}*");
            sb.AppendLine($"Folio: {_folioTicket} | Fecha: {DateTime.Now:dd/MM/yyyy HH:mm}");
            sb.AppendLine("--------------------------------");

            if (_articulosVenta.Count > 0)
            {
                sb.AppendLine("*Detalle de artículos:*");
                foreach (var art in _articulosVenta)
                {
                    string nombre = LeerPropiedad<string>(art, "NombreProducto")
                                    ?? LeerPropiedad<string>(art, "Nombre")
                                    ?? LeerPropiedad<string>(art, "Descripcion")
                                    ?? "Producto";
                    decimal cant = LeerPropiedad<decimal?>(art, "Cantidad") ?? 1m;
                    decimal sub = LeerPropiedad<decimal?>(art, "Subtotal")
                                  ?? (cant * (LeerPropiedad<decimal?>(art, "PrecioUnitario") ?? 0m));
                    sb.AppendLine($"• {cant:0.##} x {nombre} = {sub:C2}");
                }
                sb.AppendLine("--------------------------------");
            }

            sb.AppendLine($"Total de la nota: {_totalVenta:C2}");
            if (SumaPagosAgregados() > 0m)
                sb.AppendLine($"Anticipo pagado: {SumaPagosAgregados():C2}");

            sb.AppendLine($"Monto cargado a cuenta: *{montoCargado:C2}*");
            sb.AppendLine($"Nuevo saldo total pendiente: *{nuevoSaldoTotal:C2}*");
            sb.AppendLine("\n¡Gracias por su preferencia!");

            try
            {
                string url = $"https://wa.me/{digitos}?text={Uri.EscapeDataString(sb.ToString())}";
                Process.Start(new ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Venta registrada a crédito, pero no se pudo abrir WhatsApp automáticamente.\nDetalle: {ex.Message}",
                    "WhatsApp", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        // =========================================================================
        // UTILIDADES Y MODELOS AUXILIARES
        // =========================================================================
        private static bool LeerDecimal(string? texto, out decimal valor)
        {
            string limpio = (texto ?? string.Empty).Trim().Replace("$", "").Replace(',', '.');
            if (string.IsNullOrWhiteSpace(limpio))
            {
                valor = 0m;
                return true;
            }
            return decimal.TryParse(limpio, NumberStyles.Any, CultureInfo.InvariantCulture, out valor) && valor >= 0m;
        }

        private static T? LeerPropiedad<T>(object obj, string propName)
        {
            var prop = obj.GetType().GetProperty(propName);
            if (prop == null) return default;
            var val = prop.GetValue(obj);
            return val is T typed ? typed : default;
        }

        private sealed class FilaPago
        {
            public PagoVenta Pago { get; }
            public FilaPago(PagoVenta pago) => Pago = pago;

            public string Metodo => Pago.MetodoPago;
            public string Detalle => string.IsNullOrWhiteSpace(Pago.Referencia) ? "Pago directo" : Pago.Referencia;
            public decimal Monto => Pago.Monto;
        }

        private sealed class ClienteFiadoItem
        {
            public Cliente Entidad { get; }
            public ClienteFiadoItem(Cliente entidad) => Entidad = entidad;

            public string TextoSelector =>
                $"{Entidad.Nombre}   |   Deuda: {Entidad.SaldoActual:C2}   |   Disp: {Entidad.CreditoDisponible:C2}";
        }

        private sealed class BitacoraCuentasLocal
        {
            public int SiguienteFolioPago { get; set; } = 1;
            public int SiguienteFolioCargoCliente { get; set; } = 1;
            public int SiguienteFolioAbonoCliente { get; set; } = 1;
            public List<object> MovimientosProveedores { get; set; } = new();
            public List<MovimientoClienteLocal> MovimientosClientes { get; set; } = new();
            public Dictionary<int, decimal> StockVaciosPorCatalogoId { get; set; } = new();
            public List<object> MovimientosEnvases { get; set; } = new();
        }

        private sealed class MovimientoClienteLocal
        {
            public int ProveedorId { get; set; }
            public int ClienteId { get; set; }
            public DateTime Fecha { get; set; }
            public string Folio { get; set; } = string.Empty;
            public string Concepto { get; set; } = string.Empty;
            public decimal Cargo { get; set; }
            public decimal Abono { get; set; }
            public decimal SaldoResultante { get; set; }
        }
    }
}
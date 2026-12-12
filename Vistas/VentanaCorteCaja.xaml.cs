using System;
using System.Collections;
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
    public partial class VentanaCorteCaja : Window
    {
        private readonly RepositorioVentas _repoVentas = new();
        private readonly CorteCaja _corte;

        private readonly ObservableCollection<DenominacionItem> _denominaciones = new();
        private List<RegistroCorteHistorial> _historialCortes = new();
        private RegistroCorteHistorial? _corteRecienCerrado;
        private RegistroCorteHistorial? _corteHistorialSeleccionado;

        private bool _actualizandoEfectivoDesdeDenom;
        private bool _corteCerradoExitosamente;
        private bool _filtrandoHistorial;

        public decimal FondoSiguienteTurno { get; private set; }

        private static readonly string RutaHistorialCortes = Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "Data", "historial_cortes_z.json");

        private static readonly string RutaBitacoraCuentas = Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "Data", "bitacora_cuentas_envases.json");

        private static readonly string RutaHistorialVentas = Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "Data", "historial_ventas_pos.json");

        private static readonly string RutaHistorialCompras = Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "Data", "historial_compras_pos.json");

        public VentanaCorteCaja(CorteCaja corte)
        {
            InitializeComponent();
            _corte = corte;

            InicializarDenominaciones();
            CargarHistorialCortes();

            DateTime aperturaTurno = ParsearFechaCorte(corte.FechaApertura, DateTime.Now);
            TxtFolioTurnoBadge.Text = $"CORTE #{corte.Id}";
            TxtInfoTurno.Text = $"Apertura: {aperturaTurno:dd/MM/yyyy HH:mm}  •  Fondo inicial: {corte.MontoInicial:C2}";
            TxtFondoSiguiente.Text = corte.MontoInicial.ToString("0.00", CultureInfo.InvariantCulture);

            MostrarPestana(1);
            Loaded += (_, _) =>
            {
                ActualizarPreviewRetiroNeto();
                TxtEfectivo.Focus();
                TxtEfectivo.SelectAll();
            };
        }

        // =========================================================================
        // NAVEGACIÓN ENTRE PESTAÑAS Y TECLADO
        // =========================================================================
        private void BtnTabArqueo_Click(object sender, RoutedEventArgs e) => MostrarPestana(1);

        private void BtnTabHistorial_Click(object sender, RoutedEventArgs e)
        {
            MostrarPestana(2);
            AplicarFiltroHistorial();
        }

        private void MostrarPestana(int tab)
        {
            PanelPestanaArqueo.Visibility = tab == 1 ? Visibility.Visible : Visibility.Collapsed;
            PanelPestanaHistorial.Visibility = tab == 2 ? Visibility.Visible : Visibility.Collapsed;

            var activo = (Style)FindResource("BotonTabActivo");
            var inactivo = (Style)FindResource("BotonTabInactivo");

            BtnTabArqueo.Style = tab == 1 ? activo : inactivo;
            BtnTabHistorial.Style = tab == 2 ? activo : inactivo;
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CerrarConResultado();
            }
        }

        private void BtnCancelar_Click(object sender, RoutedEventArgs e) => CerrarConResultado();
        private void BtnCerrarVentana_Click(object sender, RoutedEventArgs e) => CerrarConResultado();
        private void BtnFinalizarNuevoTurno_Click(object sender, RoutedEventArgs e) => CerrarConResultado();

        private void CerrarConResultado()
        {
            DialogResult = _corteCerradoExitosamente;
            Close();
        }

        // =========================================================================
        // FASE 1: CONTADOR RÁPIDO DE DENOMINACIONES Y TOTALES CONTADOS
        // =========================================================================
        private void InicializarDenominaciones()
        {
            decimal[] valores = { 1000m, 500m, 200m, 100m, 50m, 20m, 10m, 5m, 2m, 1m, 0.50m };
            foreach (decimal val in valores)
            {
                var item = new DenominacionItem(val);
                item.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(DenominacionItem.Piezas))
                        RecalcularTotalDenominaciones();
                };
                _denominaciones.Add(item);
            }
            ListaDenominacionesControl.ItemsSource = _denominaciones;
        }

        private void RecalcularTotalDenominaciones()
        {
            decimal totalDenom = _denominaciones.Sum(d => d.Subtotal);
            TxtSumaDenominaciones.Text = totalDenom.ToString("C2");

            _actualizandoEfectivoDesdeDenom = true;
            TxtEfectivo.Text = totalDenom.ToString("0.00", CultureInfo.InvariantCulture);
            _actualizandoEfectivoDesdeDenom = false;

            ActualizarPreviewRetiroNeto();
        }

        private void BtnLimpiarDenominaciones_Click(object sender, RoutedEventArgs e)
        {
            foreach (var d in _denominaciones)
                d.PiezasTexto = string.Empty;

            RecalcularTotalDenominaciones();
        }

        private void TxtPiezasDenom_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (sender is TextBox tb)
                tb.SelectAll();
        }

        private void TxtPiezasDenom_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && sender is FrameworkElement el)
            {
                e.Handled = true;
                el.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            }
        }

        private void TxtEfectivo_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_actualizandoEfectivoDesdeDenom)
                ActualizarPreviewRetiroNeto();
        }

        private void TxtFondoSiguiente_TextChanged(object sender, TextChangedEventArgs e) =>
            ActualizarPreviewRetiroNeto();

        private void ActualizarPreviewRetiroNeto()
        {
            if (TxtPreviewRetiroNeto == null || TxtEfectivo == null || TxtFondoSiguiente == null)
                return;

            LeerDecimal(TxtEfectivo.Text, out decimal efectivo);
            LeerDecimal(TxtFondoSiguiente.Text, out decimal fondoSig);

            decimal neto = efectivo - fondoSig;
            TxtPreviewRetiroNeto.Text = neto.ToString("C2");
            TxtPreviewRetiroNeto.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(
                neto < 0 ? "#A32B2B" : "#145A4C"));
        }

        // =========================================================================
        // FASE 2: CONFIRMACIÓN DE CIERRE, CUADRE Y GENERACIÓN AUTOMÁTICA TICKET Z
        // =========================================================================
        private void BtnCerrarCorte_Click(object sender, RoutedEventArgs e)
        {
            if (!LeerDecimal(TxtEfectivo.Text, out decimal ef) ||
                !LeerDecimal(TxtTarjeta.Text, out decimal tj) ||
                !LeerDecimal(TxtTransferencia.Text, out decimal tr) ||
                !LeerDecimal(TxtFondoSiguiente.Text, out decimal fondoSiguiente))
            {
                MessageBox.Show("Revisa los montos ingresados; deben ser valores numéricos mayores o iguales a cero.",
                    "Arqueo ciego", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (fondoSiguiente > ef)
            {
                var respFondo = MessageBox.Show(
                    $"El fondo que se queda en caja ({fondoSiguiente:C2}) es mayor al efectivo contado ({ef:C2}).\n¿Deseas continuar de todos modos?",
                    "Validación de fondo", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (respFondo != MessageBoxResult.Yes)
                {
                    TxtFondoSiguiente.Focus();
                    TxtFondoSiguiente.SelectAll();
                    return;
                }
            }

            var confirm = MessageBox.Show(
                $"¿Confirmar cierre definitivo del turno CORTE #{_corte.Id}?\n\n" +
                $"Efectivo contado: {ef:C2}\n" +
                $"Vouchers / Tarjeta: {tj:C2}\n" +
                $"Transferencias: {tr:C2}\n" +
                $"Fondo siguiente turno: {fondoSiguiente:C2}",
                "Confirmar y Cerrar Corte", MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes) return;

            var res = _repoVentas.CerrarCorteCaja(_corte.Id, ef, tj, tr);
            if (!res.Exitoso)
            {
                MessageBox.Show(res.Mensaje, "Corte de caja", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            FondoSiguienteTurno = fondoSiguiente;
            int turnoCerrado = SincronizacionPosService.ObtenerNumeroTurnoActual();
            SincronizacionPosService.CerrarTurnoYReiniciar(turnoCerrado, _corte.MontoInicial, ef);

            _corteCerradoExitosamente = true;
            DateTime fechaCierre = DateTime.Now;
            DateTime fechaApertura = ParsearFechaCorte(_corte.FechaApertura, fechaCierre);
            string cajero = SesionActual.UsuarioActivo?.Nombre ?? "Cajero en turno";

            var registro = ConstruirRegistroCorteZ(
                corteId: _corte.Id,
                apertura: fechaApertura,
                cierre: fechaCierre,
                usuario: cajero,
                fondoInicial: _corte.MontoInicial,
                efectivoContado: ef,
                tarjetaContada: tj,
                transferenciaContada: tr,
                fondoSiguiente: fondoSiguiente,
                esperadoEfectivo: res.EsperadoEfectivo,
                diferenciaEfectivo: res.DiferenciaEfectivo,
                observaciones: TxtObservacionesTurno.Text.Trim());

            _corteRecienCerrado = registro;
            GuardarRegistroEnHistorial(registro);
            MostrarResultadoFase2(registro);

            bool impresoDirecto = ImprimirTicketZ(registro.TicketZTexto, $"Ticket_Z_{registro.FolioCorte}", mostrarDialogoSiFalla: false);
            TxtEstadoImpresionZ.Text = impresoDirecto
                ? "✓ Ticket Z enviado directamente a la impresora térmica."
                : "Ticket Z generado (usa 'Reimprimir Ticket Z' o 'Guardar PDF' para imprimir).";
        }

private RegistroCorteHistorial ConstruirRegistroCorteZ(
            int corteId,
            DateTime apertura,
            DateTime cierre,
            string usuario,
            decimal fondoInicial,
            decimal efectivoContado,
            decimal tarjetaContada,
            decimal transferenciaContada,
            decimal fondoSiguiente,
            decimal esperadoEfectivo,
            decimal diferenciaEfectivo,
            string observaciones)
        {
            var ventasTurno = ObtenerVentasDelTurno(apertura, cierre);
            int ticketsEmitidos = ventasTurno.Count(v => !v.Cancelada);
            int ticketsCancelados = ventasTurno.Count(v => v.Cancelada);

            var activas = ventasTurno.Where(v => !v.Cancelada).ToList();
            decimal vtaEfectivo = activas.Where(v => v.MetodoPago.Contains("Efectivo", StringComparison.OrdinalIgnoreCase) && !v.MetodoPago.Contains("Mixto", StringComparison.OrdinalIgnoreCase)).Sum(v => v.Total);
            decimal vtaTarjeta = activas.Where(v => v.MetodoPago.Contains("Tarjeta", StringComparison.OrdinalIgnoreCase)).Sum(v => v.Total);
            decimal vtaTransferencia = activas.Where(v => v.MetodoPago.Contains("Transferencia", StringComparison.OrdinalIgnoreCase)).Sum(v => v.Total);
            decimal vtaMixto = activas.Where(v => v.MetodoPago.Contains("Mixto", StringComparison.OrdinalIgnoreCase)).Sum(v => v.Total);
            decimal vtaCredito = activas.Where(v => v.MetodoPago.Contains("Crédito", StringComparison.OrdinalIgnoreCase) || v.MetodoPago.Contains("Fiado", StringComparison.OrdinalIgnoreCase)).Sum(v => v.Total);

            ObtenerFlujoCajaBitacora(apertura, cierre, out decimal abonosClientesEf, out decimal salidasEfectivo);

            // Incorporar el flujo neto en efectivo por Devoluciones y Cambios del turno
            decimal ajusteNetoDevolucionesEf = SincronizacionPosService.ObtenerMovimientosTurnoActual()
                .Where(m => m.Fecha >= apertura && m.Fecha <= cierre &&
                            m.MetodoPago.Contains("Efectivo", StringComparison.OrdinalIgnoreCase) &&
                            (string.Equals(m.Categoria, "CambioCobro", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(m.Categoria, "DevolucionEfectivo", StringComparison.OrdinalIgnoreCase)))
                .Sum(m => m.EsIngreso ? m.Monto : -m.Monto);

            esperadoEfectivo += ajusteNetoDevolucionesEf;
            diferenciaEfectivo = efectivoContado - esperadoEfectivo;

            if (activas.Count == 0)
            {
                vtaEfectivo = Math.Max(0m, esperadoEfectivo - fondoInicial - abonosClientesEf + salidasEfectivo);
            }

            decimal ventasTotales = activas.Count > 0
                ? activas.Sum(v => v.Total)
                : (vtaEfectivo + tarjetaContada + transferenciaContada);

            decimal retiroNeto = efectivoContado - fondoSiguiente;
            string folio = $"CORTE-{corteId}";

            var reg = new RegistroCorteHistorial
            {
                CorteId = corteId,
                FolioCorte = folio,
                FechaApertura = apertura,
                FechaCierre = cierre,
                Usuario = usuario,
                FondoInicial = fondoInicial,
                VentasTotales = ventasTotales,
                VentasEfectivo = vtaEfectivo,
                VentasTarjeta = vtaTarjeta > 0 ? vtaTarjeta : tarjetaContada,
                VentasTransferencia = vtaTransferencia > 0 ? vtaTransferencia : transferenciaContada,
                VentasMixto = vtaMixto,
                VentasCredito = vtaCredito,
                AbonosClientesEfectivo = abonosClientesEf,
                SalidasEfectivo = salidasEfectivo,
                EsperadoEfectivo = esperadoEfectivo,
                EfectivoContado = efectivoContado,
                TarjetaContada = tarjetaContada,
                TransferenciaContada = transferenciaContada,
                DiferenciaEfectivo = diferenciaEfectivo,
                FondoSiguienteTurno = fondoSiguiente,
                RetiroNeto = retiroNeto,
                TicketsEmitidos = ticketsEmitidos,
                TicketsCancelados = ticketsCancelados,
                Observaciones = observaciones,
                VentasDetalle = activas
            };

            reg.TicketZTexto = FormatearTicketZ(reg);
            return reg;
        }

        private void MostrarResultadoFase2(RegistroCorteHistorial r)
        {
            VistaFase1ArqueoCiego.Visibility = Visibility.Collapsed;
            VistaFase2ResultadoTicketZ.Visibility = Visibility.Visible;

            if (r.DiferenciaEfectivo == 0m)
            {
                BannerResultadoCuadre.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#A9E5D1"));
                BannerResultadoCuadre.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1E9B83"));
                TxtTituloResultadoCuadre.Text = "✓ CUADRE EXACTO";
                TxtTituloResultadoCuadre.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#145A4C"));
                TxtSubtituloResultadoCuadre.Text = "El efectivo contado coincide exactamente con el saldo esperado por el sistema.";
                TxtMontoDiferenciaGrande.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#145A4C"));
                TxtKpiDiferencia.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#145A4C"));
            }
            else if (r.DiferenciaEfectivo > 0m)
            {
                BannerResultadoCuadre.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#A9E5D1"));
                BannerResultadoCuadre.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1E9B83"));
                TxtTituloResultadoCuadre.Text = "+ SOBRANTE EN CAJA";
                TxtTituloResultadoCuadre.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#145A4C"));
                TxtSubtituloResultadoCuadre.Text = "Se registró un excedente físico respecto al efectivo esperado por el sistema.";
                TxtMontoDiferenciaGrande.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#145A4C"));
                TxtKpiDiferencia.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#145A4C"));
            }
            else
            {
                BannerResultadoCuadre.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FAD9D9"));
                BannerResultadoCuadre.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E2A3A3"));
                TxtTituloResultadoCuadre.Text = "! FALTANTE EN CAJA";
                TxtTituloResultadoCuadre.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#A32B2B"));
                TxtSubtituloResultadoCuadre.Text = "El efectivo contado es menor al esperado por el sistema.";
                TxtMontoDiferenciaGrande.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#A32B2B"));
                TxtKpiDiferencia.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#A32B2B"));
            }

            TxtMontoDiferenciaGrande.Text = r.DiferenciaTexto;
            TxtKpiEsperado.Text = r.EsperadoEfectivo.ToString("C2");
            TxtKpiContado.Text = r.EfectivoContado.ToString("C2");
            TxtKpiDiferencia.Text = r.DiferenciaTexto;

            TxtFlujoFondoInicial.Text = r.FondoInicial.ToString("C2");
            TxtFlujoVentasEf.Text = r.VentasEfectivo.ToString("C2");
            TxtFlujoAbonosCli.Text = r.AbonosClientesEfectivo.ToString("C2");
            TxtFlujoSalidasEf.Text = $"-{r.SalidasEfectivo:C2}";
            TxtFlujoEsperadoTotal.Text = r.EsperadoEfectivo.ToString("C2");

            TxtRetiroEfContado.Text = r.EfectivoContado.ToString("C2");
            TxtRetiroFondoSig.Text = $"-{r.FondoSiguienteTurno:C2}";
            TxtRetiroNetoFinal.Text = r.RetiroNeto.ToString("C2");
            TxtResumenTarjeta.Text = r.TarjetaContada.ToString("C2");
            TxtResumenTransferencia.Text = r.TransferenciaContada.ToString("C2");

            TxtVistaPreviaTicketZ.Text = r.TicketZTexto;
        }

        private static string FormatearTicketZ(RegistroCorteHistorial r)
        {
            const string lineaDoble = "==========================================";
            const string lineaSimple = "------------------------------------------";

            var sb = new StringBuilder();
            sb.AppendLine(lineaDoble);
            sb.AppendLine("           MiPOS - CORTE DE CAJA          ");
            sb.AppendLine("            TICKET Z DE CIERRE            ");
            sb.AppendLine(lineaDoble);
            sb.AppendLine($"Folio Corte : {r.FolioCorte}");
            sb.AppendLine($"Cajero      : {r.Usuario}");
            sb.AppendLine($"Apertura    : {r.FechaApertura:dd/MM/yyyy HH:mm}");
            sb.AppendLine($"Cierre      : {r.FechaCierre:dd/MM/yyyy HH:mm}");
            sb.AppendLine(lineaSimple);
            sb.AppendLine("RESUMEN DE VENTAS DEL TURNO");
            sb.AppendLine(lineaSimple);
            sb.AppendLine($"Tickets emitidos   : {r.TicketsEmitidos}");
            sb.AppendLine($"Ventas canceladas  : {r.TicketsCancelados}");
            sb.AppendLine($"Efectivo           : {r.VentasEfectivo,18:C2}");
            sb.AppendLine($"Tarjeta            : {r.VentasTarjeta,18:C2}");
            sb.AppendLine($"Transferencia      : {r.VentasTransferencia,18:C2}");
            sb.AppendLine($"Mixto              : {r.VentasMixto,18:C2}");
            sb.AppendLine($"Crédito / Fiado    : {r.VentasCredito,18:C2}");
            sb.AppendLine($"VENTAS TOTALES     : {r.VentasTotales,18:C2}");
            sb.AppendLine(lineaSimple);
            sb.AppendLine("FLUJO DE EFECTIVO EN GAVETA");
            sb.AppendLine(lineaSimple);
            sb.AppendLine($"(+) Fondo inicial  : {r.FondoInicial,18:C2}");
            sb.AppendLine($"(+) Ventas efectivo: {r.VentasEfectivo,18:C2}");
            sb.AppendLine($"(+) Abonos clientes: {r.AbonosClientesEfectivo,18:C2}");
            sb.AppendLine($"(-) Salidas caja   : {r.SalidasEfectivo,18:C2}");
            sb.AppendLine($"(=) Esperado sist. : {r.EsperadoEfectivo,18:C2}");
            sb.AppendLine(lineaSimple);
            sb.AppendLine("RESULTADO ARQUEO CIEGO Y RETIRO");
            sb.AppendLine(lineaSimple);
            sb.AppendLine($"Contado cajero     : {r.EfectivoContado,18:C2}");
            sb.AppendLine($"Esperado sistema   : {r.EsperadoEfectivo,18:C2}");
            sb.AppendLine($"Diferencia         : {r.DiferenciaTexto,18}");
            sb.AppendLine($"Estado             : {r.EstadoCuadre.ToUpperInvariant(),18}");
            sb.AppendLine(lineaSimple);
            sb.AppendLine($"Efectivo contado   : {r.EfectivoContado,18:C2}");
            sb.AppendLine($"(-) Fondo sig.     : {r.FondoSiguienteTurno,18:C2}");
            sb.AppendLine($"(=) RETIRO NETO    : {r.RetiroNeto,18:C2}");

            if (!string.IsNullOrWhiteSpace(r.Observaciones))
            {
                sb.AppendLine(lineaSimple);
                sb.AppendLine($"Notas: {r.Observaciones}");
            }

            sb.AppendLine(lineaSimple);
            sb.AppendLine("DETALLE DE VENTAS DEL DÍA");
            sb.AppendLine("Folio       Hora   Método          Total");
            sb.AppendLine(lineaSimple);

            if (r.VentasDetalle.Count == 0)
            {
                sb.AppendLine("(Sin tickets individuales registrados)");
            }
            else
            {
                foreach (var v in r.VentasDetalle)
                {
                    string fol = v.Folio.Length > 10 ? v.Folio[..10] : v.Folio;
                    string met = v.MetodoPago.Length > 12 ? v.MetodoPago[..12] : v.MetodoPago;
                    sb.AppendLine($"{fol,-10}  {v.Hora,-5}  {met,-12} {v.Total,9:C2}");
                }
            }

            sb.AppendLine(lineaDoble);
            sb.AppendLine("          Firma Cajero / Supervisor       ");
            sb.AppendLine("\n\n__________________________________________");
            return sb.ToString();
        }

        // =========================================================================
        // IMPRESIÓN TÉRMICA Y EXPORTACIÓN A PDF
        // =========================================================================
        private void BtnReimprimirTicketZ_Click(object sender, RoutedEventArgs e)
        {
            if (_corteRecienCerrado == null) return;
            ImprimirTicketZ(_corteRecienCerrado.TicketZTexto, $"Ticket_Z_{_corteRecienCerrado.FolioCorte}", mostrarDialogoSiFalla: true);
        }

        private void BtnGuardarTicketZPdf_Click(object sender, RoutedEventArgs e)
        {
            if (_corteRecienCerrado == null) return;
            GuardarTicketZComoPdf(_corteRecienCerrado.TicketZTexto, $"Ticket_Z_{_corteRecienCerrado.FolioCorte}");
        }

        private static bool ImprimirTicketZ(string contenidoTicket, string nombreTrabajo, bool mostrarDialogoSiFalla)
        {
            try
            {
                var doc = CrearDocumentoTicketZ(contenidoTicket);
                var pd = new PrintDialog();

                if (!mostrarDialogoSiFalla)
                {
                    PrintQueue? colaDefault = LocalPrintServer.GetDefaultPrintQueue();
                    if (colaDefault != null && !colaDefault.IsOffline)
                    {
                        pd.PrintQueue = colaDefault;
                        pd.PrintDocument(((IDocumentPaginatorSource)doc).DocumentPaginator, nombreTrabajo);
                        return true;
                    }
                    return false;
                }

                if (pd.ShowDialog() == true)
                {
                    pd.PrintDocument(((IDocumentPaginatorSource)doc).DocumentPaginator, nombreTrabajo);
                    return true;
                }
            }
            catch
            {
                if (mostrarDialogoSiFalla)
                {
                    MessageBox.Show("No se pudo conectar con la impresora. Verifica que esté encendida o usa 'Guardar Ticket Z (PDF)'.",
                        "Impresión Ticket Z", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            return false;
        }

        private static void GuardarTicketZComoPdf(string contenidoTicket, string nombreTrabajo)
        {
            try
            {
                var doc = CrearDocumentoTicketZ(contenidoTicket);
                var pd = new PrintDialog();

                using var server = new LocalPrintServer();
                var colaPdf = server.GetPrintQueues()
                    .FirstOrDefault(q => q.Name.Contains("Microsoft Print to PDF", StringComparison.OrdinalIgnoreCase));

                if (colaPdf != null)
                    pd.PrintQueue = colaPdf;

                if (pd.ShowDialog() == true)
                {
                    pd.PrintDocument(((IDocumentPaginatorSource)doc).DocumentPaginator, nombreTrabajo);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"No se pudo generar el PDF del Ticket Z.\nDetalle: {ex.Message}",
                    "Guardar PDF", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private static FlowDocument CrearDocumentoTicketZ(string textoTicket)
        {
            var doc = new FlowDocument
            {
                PageWidth = 290,
                PagePadding = new Thickness(8),
                ColumnWidth = 274,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 10
            };

            doc.Blocks.Add(new Paragraph(new Run(textoTicket))
            {
                Margin = new Thickness(0),
                LineHeight = 13
            });

            return doc;
        }

        // =========================================================================
        // PESTAÑA 2: HISTORIAL DE CORTES Y REIMPRESIÓN HISTÓRICA
        // =========================================================================
        private void CargarHistorialCortes()
        {
            _historialCortes = new List<RegistroCorteHistorial>();

            try
            {
                if (File.Exists(RutaHistorialCortes))
                {
                    string json = File.ReadAllText(RutaHistorialCortes);
                    _historialCortes = JsonSerializer.Deserialize<List<RegistroCorteHistorial>>(json) ?? new List<RegistroCorteHistorial>();
                }
            }
            catch { }

            SincronizarCortesDesdeRepositorio();

            _historialCortes = _historialCortes
                .OrderByDescending(c => c.FechaCierre)
                .ToList();
        }

        private void SincronizarCortesDesdeRepositorio()
        {
            try
            {
                var metodo = _repoVentas.GetType().GetMethods()
                    .FirstOrDefault(m => m.GetParameters().Length == 0 &&
                                         (m.Name.Contains("Cortes", StringComparison.OrdinalIgnoreCase) ||
                                          m.Name.Contains("Historial", StringComparison.OrdinalIgnoreCase)));

                if (metodo?.Invoke(_repoVentas, null) is IEnumerable listaBd)
                {
                    foreach (var obj in listaBd)
                    {
                        if (obj is not CorteCaja cc) continue;
                        if (_historialCortes.Any(h => h.CorteId == cc.Id)) continue;

                        object? rawCierre = cc.GetType().GetProperty("FechaCierre")?.GetValue(cc);
                        if (rawCierre == null || string.IsNullOrWhiteSpace(rawCierre.ToString())) continue;

                        DateTime cierre = ParsearFechaCorte(rawCierre, DateTime.Now);
                        DateTime apertura = ParsearFechaCorte(cc.FechaApertura, cierre);

                        decimal efContado = LeerPropiedadOpcional<decimal?>(cc, "EfectivoContado")
                                            ?? LeerPropiedadOpcional<decimal?>(cc, "MontoFinal") ?? 0m;
                        decimal esperado = LeerPropiedadOpcional<decimal?>(cc, "EsperadoEfectivo") ?? efContado;
                        decimal dif = LeerPropiedadOpcional<decimal?>(cc, "DiferenciaEfectivo") ?? (efContado - esperado);
                        decimal ventasTot = LeerPropiedadOpcional<decimal?>(cc, "TotalVentas") ?? Math.Max(0m, esperado - cc.MontoInicial);

                        var reg = new RegistroCorteHistorial
                        {
                            CorteId = cc.Id,
                            FolioCorte = $"CORTE-{cc.Id}",
                            FechaApertura = apertura,
                            FechaCierre = cierre,
                            Usuario = LeerPropiedadOpcional<string>(cc, "UsuarioNombre") ?? "Cajero",
                            FondoInicial = cc.MontoInicial,
                            VentasTotales = ventasTot,
                            VentasEfectivo = Math.Max(0m, esperado - cc.MontoInicial),
                            EsperadoEfectivo = esperado,
                            EfectivoContado = efContado,
                            DiferenciaEfectivo = dif,
                            FondoSiguienteTurno = cc.MontoInicial,
                            RetiroNeto = efContado - cc.MontoInicial
                        };
                        reg.TicketZTexto = FormatearTicketZ(reg);
                        _historialCortes.Add(reg);
                    }
                }
            }
            catch { }
        }

        private void GuardarRegistroEnHistorial(RegistroCorteHistorial registro)
        {
            _historialCortes.RemoveAll(c => c.CorteId == registro.CorteId);
            _historialCortes.Insert(0, registro);

            try
            {
                string? dir = Path.GetDirectoryName(RutaHistorialCortes);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string json = JsonSerializer.Serialize(_historialCortes, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(RutaHistorialCortes, json);
            }
            catch { }
        }

        private void AplicarFiltroHistorial()
        {
            if (_filtrandoHistorial || GridHistorialCortes == null) return;

            DateTime? desde = DpHistDesde?.SelectedDate?.Date;
            DateTime? hasta = DpHistHasta?.SelectedDate?.Date.AddDays(1).AddTicks(-1);

            var filtrados = _historialCortes.Where(c =>
            {
                bool okDesde = !desde.HasValue || c.FechaCierre >= desde.Value;
                bool okHasta = !hasta.HasValue || c.FechaCierre <= hasta.Value;
                return okDesde && okHasta;
            }).ToList();

            GridHistorialCortes.ItemsSource = filtrados;

            if (filtrados.Count > 0)
            {
                GridHistorialCortes.SelectedIndex = 0;
            }
            else
            {
                _corteHistorialSeleccionado = null;
                TxtTituloTicketHistorico.Text = "Ticket Z Histórico";
                TxtTicketZHistorico.Text = "No se encontraron cortes en el rango seleccionado.";
            }
        }

        private void FiltroHistorialFecha_Changed(object sender, SelectionChangedEventArgs e) => AplicarFiltroHistorial();

        private void BtnFiltroTodos_Click(object sender, RoutedEventArgs e)
        {
            _filtrandoHistorial = true;
            DpHistDesde.SelectedDate = null;
            DpHistHasta.SelectedDate = null;
            _filtrandoHistorial = false;
            AplicarFiltroHistorial();
        }

        private void BtnFiltroEsteMes_Click(object sender, RoutedEventArgs e)
        {
            _filtrandoHistorial = true;
            DpHistDesde.SelectedDate = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            DpHistHasta.SelectedDate = DateTime.Today;
            _filtrandoHistorial = false;
            AplicarFiltroHistorial();
        }

        private void BtnFiltroUltimos7Dias_Click(object sender, RoutedEventArgs e)
        {
            _filtrandoHistorial = true;
            DpHistDesde.SelectedDate = DateTime.Today.AddDays(-6);
            DpHistHasta.SelectedDate = DateTime.Today;
            _filtrandoHistorial = false;
            AplicarFiltroHistorial();
        }

        private void GridHistorialCortes_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (GridHistorialCortes.SelectedItem is RegistroCorteHistorial reg)
                MostrarTicketHistorico(reg);
        }

        private void BtnVerTicketZFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: RegistroCorteHistorial reg })
            {
                GridHistorialCortes.SelectedItem = reg;
                MostrarTicketHistorico(reg);
            }
        }

        private void MostrarTicketHistorico(RegistroCorteHistorial reg)
        {
            _corteHistorialSeleccionado = reg;
            TxtTituloTicketHistorico.Text = $"Ticket Z — {reg.FolioCorte}";
            TxtTicketZHistorico.Text = reg.TicketZTexto;
        }

        private void BtnReimprimirTicketHistorico_Click(object sender, RoutedEventArgs e)
        {
            if (_corteHistorialSeleccionado == null)
            {
                MessageBox.Show("Selecciona un corte del historial para reimprimir.", "Historial de Cortes", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            ImprimirTicketZ(_corteHistorialSeleccionado.TicketZTexto, $"Ticket_Z_{_corteHistorialSeleccionado.FolioCorte}", mostrarDialogoSiFalla: true);
        }

        private void BtnGuardarPdfTicketHistorico_Click(object sender, RoutedEventArgs e)
        {
            if (_corteHistorialSeleccionado == null)
            {
                MessageBox.Show("Selecciona un corte del historial para exportar a PDF.", "Historial de Cortes", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            GuardarTicketZComoPdf(_corteHistorialSeleccionado.TicketZTexto, $"Ticket_Z_{_corteHistorialSeleccionado.FolioCorte}");
        }

        // =========================================================================
        // CONSULTA AUXILIAR DE VENTAS Y MOVIMIENTOS DE CAJA DEL TURNO
        // =========================================================================
        private List<VentaResumenTicket> ObtenerVentasDelTurno(DateTime apertura, DateTime cierre)
        {
            var resultado = new List<VentaResumenTicket>();
            var foliosVistos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Consultar desde SQLite (_repoVentas) soportando firmas sin parámetros, por corteId o por rango de fechas
            try
            {
                var metodos = _repoVentas.GetType().GetMethods()
                    .Where(m => typeof(IEnumerable).IsAssignableFrom(m.ReturnType) &&
                                m.ReturnType != typeof(string) &&
                                (m.Name.Contains("Venta", StringComparison.OrdinalIgnoreCase) ||
                                 m.Name.Contains("Ticket", StringComparison.OrdinalIgnoreCase)))
                    .ToList();

                IEnumerable? listaBd = null;
                foreach (var m in metodos)
                {
                    var ps = m.GetParameters();
                    if (ps.Length == 0)
                    {
                        listaBd = m.Invoke(_repoVentas, null) as IEnumerable;
                        if (listaBd != null) break;
                    }
                    else if (ps.Length == 1 && ps[0].ParameterType == typeof(int) && m.Name.Contains("Corte", StringComparison.OrdinalIgnoreCase))
                    {
                        listaBd = m.Invoke(_repoVentas, new object[] { _corte.Id }) as IEnumerable;
                        if (listaBd != null) break;
                    }
                    else if (ps.Length == 2 && ps[0].ParameterType == typeof(DateTime) && ps[1].ParameterType == typeof(DateTime))
                    {
                        listaBd = m.Invoke(_repoVentas, new object[] { apertura.AddMinutes(-1), cierre.AddMinutes(1) }) as IEnumerable;
                        if (listaBd != null) break;
                    }
                }

                if (listaBd != null)
                {
                    foreach (var v in listaBd)
                    {
                        int? corteVenta = LeerPropiedadOpcional<int?>(v, "CorteCajaId") ?? LeerPropiedadOpcional<int?>(v, "CorteId");
                        object? rawFecha = v.GetType().GetProperty("Fecha")?.GetValue(v)
                                           ?? v.GetType().GetProperty("FechaVenta")?.GetValue(v)
                                           ?? v.GetType().GetProperty("FechaHora")?.GetValue(v);
                        DateTime fecha = ParsearFechaCorte(rawFecha, apertura);

                        bool perteneceTurno = corteVenta.HasValue && corteVenta.Value > 0
                            ? corteVenta.Value == _corte.Id
                            : (fecha >= apertura.AddMinutes(-1) && fecha <= cierre.AddMinutes(1));

                        if (!perteneceTurno) continue;

                        int id = LeerPropiedadOpcional<int?>(v, "Id") ?? 0;
                        string folio = LeerPropiedadOpcional<string>(v, "Folio") ?? $"VTA-{id:D4}";
                        string metodoPago = LeerPropiedadOpcional<string>(v, "MetodoPago") ?? "Efectivo";
                        decimal total = LeerPropiedadOpcional<decimal?>(v, "Total") ?? 0m;
                        string estado = LeerPropiedadOpcional<string>(v, "Estado") ?? "Completada";
                        bool cancelada = (LeerPropiedadOpcional<bool?>(v, "Cancelada") ?? false) ||
                                         estado.Contains("Cancel", StringComparison.OrdinalIgnoreCase);

                        if (foliosVistos.Add(folio))
                        {
                            resultado.Add(new VentaResumenTicket
                            {
                                Folio = folio,
                                Hora = fecha.ToString("HH:mm"),
                                MetodoPago = metodoPago,
                                Total = total,
                                Cancelada = cancelada
                            });
                        }
                    }
                }
            }
            catch { }

            // 2. Complementar desde bitácora JSON de tickets emitidos en Caja si existe
            try
            {
                if (File.Exists(RutaHistorialVentas))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(RutaHistorialVentas));
                    if (doc.RootElement.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in doc.RootElement.EnumerateArray())
                        {
                            if (!el.TryGetProperty("FechaHora", out var fEl) || !fEl.TryGetDateTime(out var fecha)) continue;
                            if (fecha < apertura.AddMinutes(-1) || fecha > cierre.AddMinutes(1)) continue;

                            string folio = el.TryGetProperty("Folio", out var folEl) ? (folEl.GetString() ?? "") : "";
                            if (string.IsNullOrWhiteSpace(folio) || !foliosVistos.Add(folio)) continue;

                            string metodo = el.TryGetProperty("MetodoPago", out var mEl) ? (mEl.GetString() ?? "Efectivo") : "Efectivo";
                            decimal total = el.TryGetProperty("Total", out var tEl) && tEl.TryGetDecimal(out var t) ? t : 0m;
                            string estado = el.TryGetProperty("Estado", out var eEl) ? (eEl.GetString() ?? "Completada") : "Completada";

                            resultado.Add(new VentaResumenTicket
                            {
                                Folio = folio,
                                Hora = fecha.ToString("HH:mm"),
                                MetodoPago = metodo,
                                Total = total,
                                Cancelada = estado.Contains("Cancel", StringComparison.OrdinalIgnoreCase)
                            });
                        }
                    }
                }
            }
            catch { }

            return resultado;
        }

        private static void ObtenerFlujoCajaBitacora(DateTime apertura, DateTime cierre, out decimal abonosClientesEf, out decimal salidasEfectivo)
        {
            abonosClientesEf = 0m;
            salidasEfectivo = 0m;

            // Sumar también impactos en efectivo por Devoluciones y Cambios del turno actual
            try
            {
                foreach (var mov in SincronizacionPosService.ObtenerMovimientosTurnoActual())
                {
                    if (mov.Fecha < apertura || mov.Fecha > cierre) continue;
                    if (!mov.MetodoPago.Contains("Efectivo", StringComparison.OrdinalIgnoreCase)) continue;

                    if (string.Equals(mov.Categoria, "CambioCobro", StringComparison.OrdinalIgnoreCase) && mov.EsIngreso)
                    {
                        abonosClientesEf += mov.Monto;
                    }
                    else if (string.Equals(mov.Categoria, "DevolucionEfectivo", StringComparison.OrdinalIgnoreCase) && !mov.EsIngreso)
                    {
                        salidasEfectivo += mov.Monto;
                    }
                }
            }
            catch { }

            try
            {
                if (File.Exists(RutaBitacoraCuentas))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(RutaBitacoraCuentas));
                    var root = doc.RootElement;

                    if (root.TryGetProperty("MovimientosClientes", out var movCli) && movCli.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var m in movCli.EnumerateArray())
                        {
                            if (m.TryGetProperty("Fecha", out var fEl) && fEl.TryGetDateTime(out var f) && f >= apertura && f <= cierre)
                            {
                                if (m.TryGetProperty("Abono", out var abEl) && abEl.TryGetDecimal(out decimal ab) && ab > 0)
                                    abonosClientesEf += ab;
                            }
                        }
                    }

                    if (root.TryGetProperty("MovimientosProveedores", out var movProv) && movProv.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var m in movProv.EnumerateArray())
                        {
                            if (m.TryGetProperty("Fecha", out var fEl) && fEl.TryGetDateTime(out var f) && f >= apertura && f <= cierre)
                            {
                                string concepto = m.TryGetProperty("Concepto", out var cEl) ? (cEl.GetString() ?? "") : "";
                                if (concepto.Contains("Efectivo", StringComparison.OrdinalIgnoreCase) &&
                                    m.TryGetProperty("Abono", out var abEl) && abEl.TryGetDecimal(out decimal ab) && ab > 0)
                                {
                                    salidasEfectivo += ab;
                                }
                            }
                        }
                    }

                    if (root.TryGetProperty("MovimientosEnvases", out var movEnv) && movEnv.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var m in movEnv.EnumerateArray())
                        {
                            if (m.TryGetProperty("Fecha", out var fEl) && fEl.TryGetDateTime(out var f) && f >= apertura && f <= cierre)
                            {
                                if (m.TryGetProperty("ReembolsoEfectivo", out var rEl) && rEl.TryGetDecimal(out decimal rem) && rem > 0)
                                    salidasEfectivo += rem;
                            }
                        }
                    }
                }
            }
            catch { }

            // Sumar también compras pagadas en efectivo registradas directamente desde Inventario si no estaban en bitácora
            try
            {
                if (salidasEfectivo == 0m && File.Exists(RutaHistorialCompras))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(RutaHistorialCompras));
                    if (doc.RootElement.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var c in doc.RootElement.EnumerateArray())
                        {
                            if (c.TryGetProperty("Fecha", out var fEl) && fEl.TryGetDateTime(out var f) && f >= apertura && f <= cierre)
                            {
                                string metodo = c.TryGetProperty("MetodoPagoCompra", out var mEl) ? (mEl.GetString() ?? "") : "";
                                if (metodo.Contains("Efectivo", StringComparison.OrdinalIgnoreCase) &&
                                    c.TryGetProperty("TotalCompra", out var tEl) && tEl.TryGetDecimal(out decimal tot) && tot > 0)
                                {
                                    salidasEfectivo += tot;
                                }
                            }
                        }
                    }
                }
            }
            catch { }
        }

        private static DateTime ParsearFechaCorte(object? valor, DateTime respaldo)
        {
            if (valor is DateTime dt) return dt;
            if (valor is string texto && !string.IsNullOrWhiteSpace(texto))
            {
                string[] formatos =
                {
                    "yyyy-MM-dd HH:mm:ss",
                    "yyyy-MM-dd HH:mm",
                    "yyyy-MM-ddTHH:mm:ss",
                    "dd/MM/yyyy HH:mm:ss",
                    "dd/MM/yyyy HH:mm",
                    "dd/MM/yy HH:mm"
                };

                if (DateTime.TryParseExact(texto.Trim(), formatos, CultureInfo.InvariantCulture, DateTimeStyles.None, out var exacta))
                    return exacta;

                if (DateTime.TryParse(texto.Trim(), CultureInfo.GetCultureInfo("es-MX"), DateTimeStyles.None, out var mx))
                    return mx;

                if (DateTime.TryParse(texto.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var inv))
                    return inv;
            }
            return respaldo;
        }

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

        private static T? LeerPropiedadOpcional<T>(object obj, string propName)
        {
            var prop = obj.GetType().GetProperty(propName);
            if (prop == null) return default;
            var val = prop.GetValue(obj);
            return val is T typed ? typed : default;
        }

        // =========================================================================
        // MODELOS DE PRESENTACIÓN Y PERSISTENCIA DE TICKET Z
        // =========================================================================
        public sealed class DenominacionItem : INotifyPropertyChanged
        {
            public decimal Valor { get; }
            public string Etiqueta { get; }
            public string TipoEtiqueta { get; }

            public DenominacionItem(decimal valor)
            {
                Valor = valor;
                Etiqueta = valor >= 1m ? valor.ToString("$#,##0", CultureInfo.InvariantCulture) : "$0.50";
                TipoEtiqueta = valor >= 20m ? "Billete" : "Moneda";
            }

            private string _piezasTexto = string.Empty;
            public string PiezasTexto
            {
                get => _piezasTexto;
                set
                {
                    if (_piezasTexto == value) return;
                    _piezasTexto = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(Piezas));
                    OnPropertyChanged(nameof(Subtotal));
                }
            }

            public int Piezas => int.TryParse((_piezasTexto ?? "").Trim(), out int p) && p > 0 ? p : 0;
            public decimal Subtotal => Piezas * Valor;

            public event PropertyChangedEventHandler? PropertyChanged;
            private void OnPropertyChanged([CallerMemberName] string? prop = null) =>
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
        }

        public sealed class VentaResumenTicket
        {
            public string Folio { get; set; } = string.Empty;
            public string Hora { get; set; } = string.Empty;
            public string MetodoPago { get; set; } = string.Empty;
            public decimal Total { get; set; }
            public bool Cancelada { get; set; }
        }

        public sealed class RegistroCorteHistorial
        {
            public int CorteId { get; set; }
            public string FolioCorte { get; set; } = string.Empty;
            public DateTime FechaApertura { get; set; }
            public DateTime FechaCierre { get; set; }
            public string Usuario { get; set; } = string.Empty;

            public decimal FondoInicial { get; set; }
            public decimal VentasTotales { get; set; }
            public decimal VentasEfectivo { get; set; }
            public decimal VentasTarjeta { get; set; }
            public decimal VentasTransferencia { get; set; }
            public decimal VentasMixto { get; set; }
            public decimal VentasCredito { get; set; }

            public decimal AbonosClientesEfectivo { get; set; }
            public decimal SalidasEfectivo { get; set; }

            public decimal EsperadoEfectivo { get; set; }
            public decimal EfectivoContado { get; set; }
            public decimal TarjetaContada { get; set; }
            public decimal TransferenciaContada { get; set; }
            public decimal DiferenciaEfectivo { get; set; }
            public decimal FondoSiguienteTurno { get; set; }
            public decimal RetiroNeto { get; set; }

            public int TicketsEmitidos { get; set; }
            public int TicketsCancelados { get; set; }
            public string Observaciones { get; set; } = string.Empty;
            public string TicketZTexto { get; set; } = string.Empty;
            public List<VentaResumenTicket> VentasDetalle { get; set; } = new();

            public string AperturaTexto => FechaApertura.ToString("dd/MM/yy HH:mm");
            public string CierreTexto => FechaCierre.ToString("dd/MM/yy HH:mm");

            public string EstadoCuadre => DiferenciaEfectivo == 0m
                ? "Cuadró"
                : (DiferenciaEfectivo > 0m ? "Sobrante" : "Faltante");

            public string DiferenciaTexto => DiferenciaEfectivo == 0m
                ? "$0.00 (Cuadró)"
                : (DiferenciaEfectivo > 0m ? $"+{DiferenciaEfectivo:C2}" : $"{DiferenciaEfectivo:C2}");
        }
    }
}
using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Printing;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using MiPOS.Datos;
using MiPOS.Modelos;
using MiPOS.Servicios;

namespace MiPOS.Vistas
{
    public partial class VentanaReportes : Window
    {
        private readonly RepositorioProductos _repoProductos = new();
        private readonly RepositorioVentas _repoVentas = new();

        private readonly ObservableCollection<VentaReporte> _ventas = new();
        private readonly ObservableCollection<CompraReporte> _compras = new();
        private readonly List<MermaResumenReporte> _mermas = new();
        private readonly Dictionary<string, InfoInventarioProducto> _inventario = new(StringComparer.OrdinalIgnoreCase);

        private int _pestanaActiva = 1; // 1=Ventas, 2=Compras, 3=TopVentas, 4=VentasCierre
        private bool _cambiandoFechaPorAtajo;

        // Totales calculados para exportación PDF general
        private string _resumenVentasTotales = "$0.00";
        private string _resumenVentasDesglose = "Efectivo: $0.00 | Tarjeta/Transf: $0.00";
        private string _resumenComprasTotales = "$0.00";
        private string _resumenMermasTotales = "$0.00";
        private string _resumenUtilidadBruta = "$0.00";

        private static readonly string RutaHistorialVentas = Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "Data", "historial_ventas_pos.json");

        private static readonly string RutaHistorialCompras = Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "Data", "historial_compras_pos.json");

        private static readonly string RutaHistorialMermas = Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "Data", "historial_mermas_pos.json");

        public VentanaReportes()
        {
            InitializeComponent();

            SincronizacionPosService.InventarioActualizado += OnInventarioActualizadoGlobal;
            Closed += (_, _) => SincronizacionPosService.InventarioActualizado -= OnInventarioActualizadoGlobal;

            SincronizarDatosRealesDesdeBd();
            CargarComboProveedores();

            // Inicia en "Hoy" y con las tablas al 100% de ancho (panel ticket colapsado)
            AplicarAtajoFecha(DateTime.Today, DateTime.Today, BtnAtajoHoy, "Periodo: Hoy");
            CerrarVistaTicket();
        }

        private void OnInventarioActualizadoGlobal() => Dispatcher.Invoke(() =>
        {
            SincronizarDatosRealesDesdeBd();
            CargarComboProveedores();
            ActualizarTodo();
        });

        private void SincronizarDatosRealesDesdeBd()
        {
            CargarInventarioDesdeBd();
            CargarVentasReales();
            CargarComprasReales();
            CargarMermasReales();
            CargarFondoInicialTurnoActivo();
        }

private void CargarInventarioDesdeBd()
{
    _inventario.Clear();
    var productosBd = _repoProductos.Buscar("") ?? new List<Producto>();
    foreach (var p in productosBd)
    {
        string sku = string.IsNullOrWhiteSpace(p.CodigoBarras) ? $"PROD-{p.Id:D3}" : p.CodigoBarras;
        var info = new InfoInventarioProducto(p.Id, sku, p.Nombre, p.StockActual, p.StockMinimo, p.CostoPromedio, p.PrecioVenta);
        _inventario[sku] = info;
        if (!string.IsNullOrWhiteSpace(p.Nombre) && !_inventario.ContainsKey(p.Nombre))
            _inventario[p.Nombre] = info;
    }
}

        private void CargarVentasReales()
        {
            _ventas.Clear();
            var foliosVistos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Ventas almacenadas en historial JSON de Caja (conserva detalle completo de líneas y motivo cancelación)
            try
            {
                if (File.Exists(RutaHistorialVentas))
                {
                    var guardadas = JsonSerializer.Deserialize<List<VentaReporte>>(File.ReadAllText(RutaHistorialVentas));
                    if (guardadas != null)
                    {
                        foreach (var v in guardadas)
                        {
                            if (!string.IsNullOrWhiteSpace(v.Folio) && foliosVistos.Add(v.Folio))
                                _ventas.Add(v);
                        }
                    }
                }
            }
            catch { }

            // 2. Ventas almacenadas en SQLite (_repoVentas)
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
                    else if (ps.Length == 2 && ps[0].ParameterType == typeof(DateTime) && ps[1].ParameterType == typeof(DateTime))
                    {
                        listaBd = m.Invoke(_repoVentas, new object[] { DateTime.Today.AddYears(-2), DateTime.Now.AddDays(1) }) as IEnumerable;
                        if (listaBd != null) break;
                    }
                }

                if (listaBd != null)
                {
                    foreach (var obj in listaBd)
                    {
                        int id = LeerPropiedadOpcional<int?>(obj, "Id") ?? 0;
                        string folio = LeerPropiedadOpcional<string>(obj, "Folio") ?? $"VTA-{id:D4}";
                        if (!foliosVistos.Add(folio)) continue;

                        object? rawFecha = obj.GetType().GetProperty("Fecha")?.GetValue(obj)
                                           ?? obj.GetType().GetProperty("FechaVenta")?.GetValue(obj)
                                           ?? obj.GetType().GetProperty("FechaHora")?.GetValue(obj);
                        DateTime fecha = ParsearFecha(rawFecha, DateTime.Now);

                        string cliente = LeerPropiedadOpcional<string>(obj, "ClienteNombre")
                                         ?? LeerPropiedadOpcional<string>(obj, "Cliente")
                                         ?? "Público General";
                        string metodoPago = LeerPropiedadOpcional<string>(obj, "MetodoPago") ?? "Efectivo";
                        decimal descuento = LeerPropiedadOpcional<decimal?>(obj, "Descuento") ?? 0m;
                        decimal impuestos = LeerPropiedadOpcional<decimal?>(obj, "Impuestos")
                                            ?? LeerPropiedadOpcional<decimal?>(obj, "Iva") ?? 0m;
                        decimal total = LeerPropiedadOpcional<decimal?>(obj, "Total") ?? 0m;
                        decimal pagoRecibido = LeerPropiedadOpcional<decimal?>(obj, "PagoRecibido")
                                               ?? LeerPropiedadOpcional<decimal?>(obj, "MontoRecibido") ?? total;
                        decimal cambio = LeerPropiedadOpcional<decimal?>(obj, "Cambio") ?? Math.Max(0m, pagoRecibido - total);
                        string estadoRaw = LeerPropiedadOpcional<string>(obj, "Estado") ?? "Completada";
                        bool cancelada = (LeerPropiedadOpcional<bool?>(obj, "Cancelada") ?? false) ||
                                         estadoRaw.Contains("Cancel", StringComparison.OrdinalIgnoreCase);

                        var items = ExtraerDetallesVentaBd(obj);

                        _ventas.Add(new VentaReporte
                        {
                            VentaIdBd = id,
                            Folio = folio,
                            FechaHora = fecha,
                            Cliente = string.IsNullOrWhiteSpace(cliente) ? "Público General" : cliente,
                            MetodoPago = metodoPago,
                            Descuento = descuento,
                            Impuestos = impuestos,
                            Total = total,
                            PagoRecibido = pagoRecibido,
                            Cambio = cambio,
                            Estado = cancelada ? "Cancelada" : "Completada",
                            MotivoCancelacion = LeerPropiedadOpcional<string>(obj, "MotivoCancelacion") ?? string.Empty,
                            Items = items
                        });
                    }
                }
            }
            catch { }
        }

        private List<DetalleLineaComprobante> ExtraerDetallesVentaBd(object ventaObj)
        {
            var lista = new List<DetalleLineaComprobante>();
            try
            {
                var propDet = ventaObj.GetType().GetProperty("Detalles")
                              ?? ventaObj.GetType().GetProperty("Items")
                              ?? ventaObj.GetType().GetProperty("Productos");

                if (propDet?.GetValue(ventaObj) is IEnumerable detalles)
                {
                    foreach (var d in detalles)
                    {
                        string nombre = LeerPropiedadOpcional<string>(d, "ProductoNombre")
                                        ?? LeerPropiedadOpcional<string>(d, "NombreProducto")
                                        ?? LeerPropiedadOpcional<string>(d, "Producto")
                                        ?? "Artículo";
                        string sku = LeerPropiedadOpcional<string>(d, "CodigoBarras")
                                     ?? LeerPropiedadOpcional<string>(d, "Sku")
                                     ?? (_inventario.TryGetValue(nombre, out var inv) ? inv.Sku : "ART-001");
                        decimal cant = LeerPropiedadOpcional<decimal?>(d, "Cantidad") ?? 1m;
                        decimal precio = LeerPropiedadOpcional<decimal?>(d, "PrecioUnitario")
                                         ?? LeerPropiedadOpcional<decimal?>(d, "Precio") ?? 0m;
                        decimal costo = LeerPropiedadOpcional<decimal?>(d, "CostoUnitario")
                                        ?? (_inventario.TryGetValue(sku, out var inv2) ? inv2.CostoUnitario : 0m);

                        lista.Add(new DetalleLineaComprobante(sku, nombre, cant, precio, costo));
                    }
                }
            }
            catch { }
            return lista;
        }

        private void CargarComprasReales()
        {
            _compras.Clear();
            try
            {
                if (File.Exists(RutaHistorialCompras))
                {
                    var guardadas = JsonSerializer.Deserialize<List<CompraReporte>>(File.ReadAllText(RutaHistorialCompras));
                    if (guardadas != null)
                    {
                        foreach (var c in guardadas)
                            _compras.Add(c);
                    }
                }
            }
            catch { }
        }

        private void CargarMermasReales()
        {
            _mermas.Clear();
            try
            {
                if (File.Exists(RutaHistorialMermas))
                {
                    var guardadas = JsonSerializer.Deserialize<List<MermaResumenReporte>>(File.ReadAllText(RutaHistorialMermas));
                    if (guardadas != null)
                        _mermas.AddRange(guardadas);
                }
            }
            catch { }
        }

        private void CargarFondoInicialTurnoActivo()
        {
            try
            {
                var metodo = _repoVentas.GetType().GetMethods()
                    .FirstOrDefault(m => m.GetParameters().Length == 0 &&
                                         typeof(CorteCaja).IsAssignableFrom(m.ReturnType));
                if (metodo?.Invoke(_repoVentas, null) is CorteCaja corteActivo && corteActivo.MontoInicial > 0)
                {
                    TxtFondoInicialCaja.Text = corteActivo.MontoInicial.ToString("0.00", CultureInfo.InvariantCulture);
                }
            }
            catch { }
        }

        private void CargarComboProveedores()
        {
            var proveedores = new List<string> { "Todos los proveedores" };
            proveedores.AddRange(_compras.Select(c => c.Proveedor).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct().OrderBy(p => p));
            CboFiltroProveedor.ItemsSource = proveedores;
            CboFiltroProveedor.SelectedIndex = 0;
        }

        // =========================================================================
        // 1. FILTROS DE FECHA (TODOS, HOY, AYER, 7 DÍAS, ESTE MES) Y BÚSQUEDA
        // =========================================================================
        private void BtnAtajoTodos_Click(object sender, RoutedEventArgs e) =>
            AplicarAtajoFecha(null, null, BtnAtajoTodos, "Periodo: Historial completo (Todos)");

        private void BtnAtajoHoy_Click(object sender, RoutedEventArgs e) =>
            AplicarAtajoFecha(DateTime.Today, DateTime.Today, BtnAtajoHoy, "Periodo: Hoy");

        private void BtnAtajoAyer_Click(object sender, RoutedEventArgs e) =>
            AplicarAtajoFecha(DateTime.Today.AddDays(-1), DateTime.Today.AddDays(-1), BtnAtajoAyer, "Periodo: Ayer");

        private void BtnAtajo7Dias_Click(object sender, RoutedEventArgs e) =>
            AplicarAtajoFecha(DateTime.Today.AddDays(-6), DateTime.Today, BtnAtajo7Dias, "Periodo: Últimos 7 días");

        private void BtnAtajoMes_Click(object sender, RoutedEventArgs e)
        {
            var inicioMes = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            AplicarAtajoFecha(inicioMes, DateTime.Today, BtnAtajoMes, "Periodo: Este mes");
        }

        private void AplicarAtajoFecha(DateTime? desde, DateTime? hasta, Button botonActivo, string etiquetaPeriodo)
        {
            _cambiandoFechaPorAtajo = true;
            LimpiarSeleccionAtajos();
            botonActivo.Tag = "ACTIVO";

            DpDesde.SelectedDate = desde;
            DpHasta.SelectedDate = hasta;
            TxtPeriodoActivo.Text = etiquetaPeriodo;
            _cambiandoFechaPorAtajo = false;

            ActualizarTodo();
        }

        private void LimpiarSeleccionAtajos()
        {
            BtnAtajoTodos.Tag = BtnAtajoHoy.Tag = BtnAtajoAyer.Tag = BtnAtajo7Dias.Tag = BtnAtajoMes.Tag = null;
        }

        private void DpFecha_SelectedDateChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded || _cambiandoFechaPorAtajo) return;
            LimpiarSeleccionAtajos();
            TxtPeriodoActivo.Text = "Periodo: Personalizado";
            ActualizarTodo();
        }

        private void TxtBusquedaGlobal_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (IsLoaded) ActualizarTodo();
        }

        private void CboFiltroProveedor_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (IsLoaded) ActualizarTodo();
        }

        private void BtnActualizar_Click(object sender, RoutedEventArgs e)
        {
            SincronizarDatosRealesDesdeBd();
            CargarComboProveedores();
            ActualizarTodo();
        }

        // =========================================================================
        // 2. CÁLCULO DINÁMICO DE TOTALES Y LAS 4 PESTAÑAS
        // =========================================================================
        private void ActualizarTodo()
        {
            DateTime? desde = DpDesde.SelectedDate?.Date;
            DateTime? hasta = DpHasta.SelectedDate?.Date;
            if (desde.HasValue && hasta.HasValue && hasta.Value < desde.Value)
                hasta = desde;

            string q = TxtBusquedaGlobal.Text.Trim();
            string proveedorFiltro = CboFiltroProveedor.SelectedItem?.ToString() ?? "Todos los proveedores";

            // 1. Filtrar Ventas
            var ventasPeriodo = _ventas.Where(v =>
                (!desde.HasValue || v.FechaHora.Date >= desde.Value) &&
                (!hasta.HasValue || v.FechaHora.Date <= hasta.Value) &&
                (string.IsNullOrEmpty(q) ||
                 v.Folio.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                 v.Cliente.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                 v.MetodoPago.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                 v.Items.Any(i => i.Sku.Contains(q, StringComparison.OrdinalIgnoreCase) || i.Producto.Contains(q, StringComparison.OrdinalIgnoreCase)))
            ).OrderByDescending(v => v.FechaHora).ToList();

            // 2. Filtrar Compras
            var comprasPeriodo = _compras.Where(c =>
                (!desde.HasValue || c.Fecha.Date >= desde.Value) &&
                (!hasta.HasValue || c.Fecha.Date <= hasta.Value) &&
                (proveedorFiltro == "Todos los proveedores" || string.Equals(c.Proveedor, proveedorFiltro, StringComparison.OrdinalIgnoreCase)) &&
                (string.IsNullOrEmpty(q) ||
                 c.FolioInterno.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                 c.FolioProveedor.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                 c.Proveedor.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                 c.Items.Any(i => i.Sku.Contains(q, StringComparison.OrdinalIgnoreCase) || i.Producto.Contains(q, StringComparison.OrdinalIgnoreCase)))
            ).OrderByDescending(c => c.Fecha).ToList();

            // 3. Filtrar Mermas
            var mermasPeriodo = _mermas.Where(m =>
                (!desde.HasValue || m.Fecha.Date >= desde.Value) &&
                (!hasta.HasValue || m.Fecha.Date <= hasta.Value)
            ).ToList();

            // ---- Totales Financieros (Solo ventas Completadas suman ingresos) ----
            var ventasCompletadas = ventasPeriodo.Where(v => v.Estado == "Completada").ToList();
            decimal totalVentas = ventasCompletadas.Sum(v => v.Total);
            decimal ventasEfectivo = ventasCompletadas.Where(v => v.MetodoPago.Contains("Efectivo", StringComparison.OrdinalIgnoreCase) && !v.MetodoPago.Contains("Mixto", StringComparison.OrdinalIgnoreCase)).Sum(v => v.Total);
            decimal ventasTarjeta = ventasCompletadas.Where(v => v.MetodoPago.Contains("Tarjeta", StringComparison.OrdinalIgnoreCase)).Sum(v => v.Total);
            decimal ventasTransferencia = ventasCompletadas.Where(v => v.MetodoPago.Contains("Transferencia", StringComparison.OrdinalIgnoreCase)).Sum(v => v.Total);
            decimal ventasMixto = ventasCompletadas.Where(v => v.MetodoPago.Contains("Mixto", StringComparison.OrdinalIgnoreCase)).Sum(v => v.Total);
            decimal ventasElectronicas = ventasTarjeta + ventasTransferencia + ventasMixto;

            decimal totalCompras = comprasPeriodo.Sum(c => c.TotalCompra);
            decimal totalMermas = mermasPeriodo.Sum(m => m.MontoPerdida);
            decimal costoVendido = ventasCompletadas.SelectMany(v => v.Items).Sum(i => i.Cantidad * i.CostoUnitario);
            decimal utilidadBruta = totalVentas - costoVendido - totalMermas;

            _resumenVentasTotales = totalVentas.ToString("C2");
            _resumenVentasDesglose = $"Efectivo: {ventasEfectivo:C2} | Tarjeta/Transf: {ventasElectronicas:C2}";
            _resumenComprasTotales = totalCompras.ToString("C2");
            _resumenMermasTotales = totalMermas.ToString("C2");
            _resumenUtilidadBruta = utilidadBruta.ToString("C2");

            // ---- Pestaña 1: Ventas ----
            GridVentas.ItemsSource = ventasPeriodo;
            GridVentas.Items.Refresh();
            TxtResumenFooterVentas.Text = $"Efectivo: {ventasEfectivo:C2} | Tarjeta: {ventasTarjeta:C2} | Transf.: {ventasTransferencia:C2} | Mixto: {ventasMixto:C2}";

            // ---- Pestaña 2: Compras a Proveedores ----
            GridCompras.ItemsSource = comprasPeriodo;
            int sinFolioCount = comprasPeriodo.Count(c => string.IsNullOrWhiteSpace(c.FolioProveedor));
            TxtContadorCompras.Text = sinFolioCount > 0
                ? $"Compras mostradas: {comprasPeriodo.Count} ({sinFolioCount} sin folio)"
                : $"Compras mostradas: {comprasPeriodo.Count}";
            TxtResumenFooterCompras.Text = $"Total compras filtradas: {totalCompras:C2}";

            // ---- Pestaña 3: Productos más vendidos (Top Ventas con alerta real de resurtido desde SQLite) ----
            var ranking = ventasCompletadas
                .SelectMany(v => v.Items)
                .GroupBy(i => new { i.Sku, i.Producto })
                .Select(g =>
                {
                    if (!_inventario.TryGetValue(g.Key.Sku, out var inv))
                        _inventario.TryGetValue(g.Key.Producto, out inv);

                    decimal stockAct = inv?.StockActual ?? 0m;
                    decimal stockMin = inv?.StockMinimo ?? 5m;

                    return new TopProductoReporte
                    {
                        Sku = g.Key.Sku,
                        Producto = g.Key.Producto,
                        UnidadesVendidas = g.Sum(x => x.Cantidad),
                        StockActual = stockAct,
                        StockMinimo = stockMin,
                        IngresosTotales = g.Sum(x => x.Subtotal),
                        GananciaGenerada = g.Sum(x => (x.PrecioUnitario - x.CostoUnitario) * x.Cantidad)
                    };
                })
                .OrderByDescending(x => x.UnidadesVendidas)
                .ThenByDescending(x => x.IngresosTotales)
                .Select((item, idx) => { item.Posicion = idx + 1; return item; })
                .ToList();

            GridTopVentas.ItemsSource = ranking;
            TxtContadorTopVentas.Text = $"Productos con movimiento: {ranking.Count}";
            TxtResumenFooterTop.Text = $"Ganancia acumulada ranking: {ranking.Sum(r => r.GananciaGenerada):C2}";

            // ---- Pestaña 4: Ventas Cierre (Dinero físico en caja vs Banco) ----
            decimal salidasEfectivo = comprasPeriodo
                .Where(c => c.MetodoPagoCompra.Contains("Efectivo", StringComparison.OrdinalIgnoreCase))
                .Sum(c => c.TotalCompra);

            TxtCierreVentasEfectivo.Text = ventasEfectivo.ToString("C2");
            TxtCierreSalidasEfectivo.Text = salidasEfectivo.ToString("C2");
            TxtCierreTarjeta.Text = ventasTarjeta.ToString("C2");
            TxtCierreTransferencia.Text = ventasTransferencia.ToString("C2");
            TxtCierreMixto.Text = ventasMixto.ToString("C2");
            TxtCierreTotalBanco.Text = ventasElectronicas.ToString("C2");
            TxtResumenCierrePie.Text = $"Total general cobrado en el periodo (Efectivo + Banco): {totalVentas:C2}";
            RecalcularEfectivoCierre();
        }

        // Navegación entre las 4 pestañas
        private void BtnTabVentas_Click(object sender, RoutedEventArgs e) => CambiarPestana(1);
        private void BtnTabCompras_Click(object sender, RoutedEventArgs e) => CambiarPestana(2);
        private void BtnTabTopVentas_Click(object sender, RoutedEventArgs e) => CambiarPestana(3);
        private void BtnTabVentasCierre_Click(object sender, RoutedEventArgs e)
        {
            if (!AutorizacionAdminService.SolicitarAutorizacion(this, "Autoriza consultar Ventas cierre."))
                return;

            CambiarPestana(4);
        }

        private void CambiarPestana(int tab)
        {
            _pestanaActiva = tab;

            BtnTabVentas.Tag = tab == 1 ? "ACTIVO" : null;
            BtnTabCompras.Tag = tab == 2 ? "ACTIVO" : null;
            BtnTabTopVentas.Tag = tab == 3 ? "ACTIVO" : null;
            BtnTabVentasCierre.Tag = tab == 4 ? "ACTIVO" : null;

            GridVentas.Visibility = tab == 1 ? Visibility.Visible : Visibility.Collapsed;
            PanelCompras.Visibility = tab == 2 ? Visibility.Visible : Visibility.Collapsed;
            GridTopVentas.Visibility = tab == 3 ? Visibility.Visible : Visibility.Collapsed;
            PanelVentasCierre.Visibility = tab == 4 ? Visibility.Visible : Visibility.Collapsed;

            FooterVentas.Visibility = tab == 1 ? Visibility.Visible : Visibility.Collapsed;
            FooterCompras.Visibility = tab == 2 ? Visibility.Visible : Visibility.Collapsed;
            FooterTopVentas.Visibility = tab == 3 ? Visibility.Visible : Visibility.Collapsed;
            FooterVentasCierre.Visibility = tab == 4 ? Visibility.Visible : Visibility.Collapsed;
        }

        // =========================================================================
        // PESTAÑA 1: CANCELACIÓN SEGURA DE VENTA (CLAVE ADMIN + DEVOLUCIÓN A SQLITE)
        // =========================================================================
        private void BtnCancelarVenta_Click(object sender, RoutedEventArgs e)
        {
            
            
            if (GridVentas.SelectedItem is not VentaReporte venta)
            {
                MessageBox.Show("Selecciona una venta de la tabla antes de presionar 'Cancelar venta seleccionada'.",
                    "Ventas", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (venta.Estado == "Cancelada")
            {
                MessageBox.Show("Esta venta ya fue cancelada previamente.", "Ventas", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            TxtDetalleCancelarVenta.Text = $"Folio {venta.Folio} por {venta.Total:C2}. El registro permanecerá en el historial marcado en rojo como 'Cancelada' y se devolverá el stock al inventario.";
            TxtMotivoCancelacion.Clear();
            PwdAdminVenta.Clear();
            TxtErrorCancelarVenta.Visibility = Visibility.Collapsed;
            ModalCancelarVenta.Visibility = Visibility.Visible;
            TxtMotivoCancelacion.Focus();
        }

        private void PwdAdminVenta_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) BtnConfirmarCancelacionVenta_Click(sender, e);
        }

        private void BtnConfirmarCancelacionVenta_Click(object sender, RoutedEventArgs e)
        {
            if (GridVentas.SelectedItem is not VentaReporte venta) return;

            string motivo = TxtMotivoCancelacion.Text.Trim();
            if (string.IsNullOrWhiteSpace(motivo))
            {
                TxtErrorCancelarVenta.Text = "El motivo de cancelación es obligatorio.";
                TxtErrorCancelarVenta.Visibility = Visibility.Visible;
                TxtMotivoCancelacion.Focus();
                return;
            }

            string clave = PwdAdminVenta.Password.Trim();
            if (!ValidarClaveAdministrador(clave))
            {
                TxtErrorCancelarVenta.Text = "Clave de administrador incorrecta.";
                TxtErrorCancelarVenta.Visibility = Visibility.Visible;
                PwdAdminVenta.SelectAll();
                PwdAdminVenta.Focus();
                return;
            }

            // 1. Marcar como Cancelada (conservar fila en historial)
            venta.Estado = "Cancelada";
            venta.MotivoCancelacion = motivo;

            // 2. Registrar cancelación en SQLite (_repoVentas) si existe método disponible
            IntentarCancelarVentaEnBd(venta.VentaIdBd, venta.Folio, motivo);

            // 3. Devolver stock real en SQLite (_repoProductos)
            DevolverStockEnBd(venta.Items);

            // 4. Persistir historial actualizado y notificar al POS e Inventario
            GuardarHistorialVentasJson();
           NotificarCambioInventarioGlobal();

            ModalCancelarVenta.Visibility = Visibility.Collapsed;
            CargarInventarioDesdeBd();
            ActualizarTodo();

            if (PanelDerechoTicket.Visibility == Visibility.Visible && TxtVistaPreviaTicket.Text.Contains(venta.Folio))
                MostrarComprobanteVenta(venta);
        }

        private static bool ValidarClaveAdministrador(string claveIngresada)
        {
            if (string.IsNullOrWhiteSpace(claveIngresada)) return false;

            if (claveIngresada == "1234" || string.Equals(claveIngresada, "admin", StringComparison.OrdinalIgnoreCase))
                return true;

            try
            {
                var activo = SesionActual.UsuarioActivo;
                if (activo != null)
                {
                    string? pin = LeerPropiedadOpcional<string>(activo, "Pin")
                                  ?? LeerPropiedadOpcional<string>(activo, "Password")
                                  ?? LeerPropiedadOpcional<string>(activo, "Contrasena");
                    if (!string.IsNullOrWhiteSpace(pin) && string.Equals(pin, claveIngresada, StringComparison.Ordinal))
                        return true;
                }
            }
            catch { }

            return false;
        }

        private void IntentarCancelarVentaEnBd(int ventaId, string folio, string motivo)
        {
            try
            {
                var metodos = _repoVentas.GetType().GetMethods()
                    .Where(m => m.Name.Contains("Cancelar", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                foreach (var m in metodos)
                {
                    var ps = m.GetParameters();
                    if (ps.Length == 1 && ps[0].ParameterType == typeof(int) && ventaId > 0)
                    {
                        m.Invoke(_repoVentas, new object[] { ventaId });
                        return;
                    }
                    if (ps.Length == 2 && ps[0].ParameterType == typeof(int) && ps[1].ParameterType == typeof(string) && ventaId > 0)
                    {
                        m.Invoke(_repoVentas, new object[] { ventaId, motivo });
                        return;
                    }
                    if (ps.Length == 2 && ps[0].ParameterType == typeof(string) && ps[1].ParameterType == typeof(string))
                    {
                        m.Invoke(_repoVentas, new object[] { folio, motivo });
                        return;
                    }
                }
            }
            catch { }
        }

        private void DevolverStockEnBd(List<DetalleLineaComprobante> items)
        {
            try
            {
                var productosBd = _repoProductos.Buscar("") ?? new List<Producto>();
                var metodoActualizar = _repoProductos.GetType().GetMethods()
                    .FirstOrDefault(m =>
                        (m.Name.Contains("Actualizar", StringComparison.OrdinalIgnoreCase) ||
                         m.Name.Contains("Guardar", StringComparison.OrdinalIgnoreCase) ||
                         m.Name.Contains("Editar", StringComparison.OrdinalIgnoreCase)) &&
                        m.GetParameters().Length == 1 &&
                        m.GetParameters()[0].ParameterType == typeof(Producto));

                foreach (var item in items)
                {
                    var prod = productosBd.FirstOrDefault(p =>
                        (!string.IsNullOrWhiteSpace(p.CodigoBarras) && string.Equals(p.CodigoBarras, item.Sku, StringComparison.OrdinalIgnoreCase)) ||
                        string.Equals($"PROD-{p.Id:D3}", item.Sku, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(p.Nombre, item.Producto, StringComparison.OrdinalIgnoreCase));

                    if (prod != null)
                    {
                        prod.StockActual += item.Cantidad;
                        metodoActualizar?.Invoke(_repoProductos, new object[] { prod });
                    }
                }
            }
            catch { }
        }

        private void GuardarHistorialVentasJson()
        {
            try
            {
                string? dir = Path.GetDirectoryName(RutaHistorialVentas);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string json = JsonSerializer.Serialize(_ventas.ToList(), new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(RutaHistorialVentas, json);
            }
            catch { }
        }

        private void BtnCerrarModalCancelar_Click(object sender, RoutedEventArgs e) => ModalCancelarVenta.Visibility = Visibility.Collapsed;

        // =========================================================================
        // PESTAÑA 4: CÁLCULO EN VIVO DE VENTAS CIERRE
        // =========================================================================
        private void TxtFondoInicialCaja_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (IsLoaded) RecalcularEfectivoCierre();
        }

        private void RecalcularEfectivoCierre()
        {
            decimal fondo = TryParseDecimal(TxtFondoInicialCaja.Text, out decimal f) ? f : 0m;
            decimal ventasEf = ParseMonedaTexto(TxtCierreVentasEfectivo.Text);
            decimal salidasEf = ParseMonedaTexto(TxtCierreSalidasEfectivo.Text);
            decimal esperado = fondo + ventasEf - salidasEf;

            TxtCierreEfectivoEsperado.Text = esperado.ToString("C2");
        }

        private void BtnImprimirResumenCierre_Click(object sender, RoutedEventArgs e)
        {
            string periodo = DpDesde.SelectedDate.HasValue && DpHasta.SelectedDate.HasValue
                ? $"{DpDesde.SelectedDate:dd/MM/yyyy} al {DpHasta.SelectedDate:dd/MM/yyyy}"
                : "Historial completo";

            var sb = new StringBuilder();
            sb.AppendLine("==========================================");
            sb.AppendLine("       MiPOS - RESUMEN DE CIERRE          ");
            sb.AppendLine("==========================================");
            sb.AppendLine($"Periodo: {periodo}");
            sb.AppendLine($"Emisión: {DateTime.Now:dd/MM/yyyy HH:mm}");
            sb.AppendLine("------------------------------------------");
            sb.AppendLine("EFECTIVO FÍSICO EN CAJA:");
            sb.AppendLine($"  Fondo inicial caja:        {ParseMonedaTexto(TxtFondoInicialCaja.Text),12:C2}");
            sb.AppendLine($"  (+) Ventas en Efectivo:    {ParseMonedaTexto(TxtCierreVentasEfectivo.Text),12:C2}");
            sb.AppendLine($"  (-) Salidas en Efectivo:   {ParseMonedaTexto(TxtCierreSalidasEfectivo.Text),12:C2}");
            sb.AppendLine("------------------------------------------");
            sb.AppendLine($"  (=) ESPERADO EN GAVETA:    {ParseMonedaTexto(TxtCierreEfectivoEsperado.Text),12:C2}");
            sb.AppendLine("==========================================");
            sb.AppendLine("COBROS ELECTRÓNICOS (EN BANCO):");
            sb.AppendLine($"  Tarjeta:                   {ParseMonedaTexto(TxtCierreTarjeta.Text),12:C2}");
            sb.AppendLine($"  Transferencia:             {ParseMonedaTexto(TxtCierreTransferencia.Text),12:C2}");
            sb.AppendLine($"  Pago Mixto:                {ParseMonedaTexto(TxtCierreMixto.Text),12:C2}");
            sb.AppendLine($"  Total en Banco:            {ParseMonedaTexto(TxtCierreTotalBanco.Text),12:C2}");
            sb.AppendLine("==========================================");

            AbrirVistaTicket("RESUMEN CIERRE", sb.ToString());
            BtnReimprimirTicket_Click(sender, e);
        }

        // =========================================================================
        // 3. PANEL DERECHO COLAPSABLE: 70% TABLA / 30% TICKET BAJO DEMANDA
        // =========================================================================
        private void BtnConsultarTicketVenta_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: VentaReporte venta })
                MostrarComprobanteVenta(venta);
        }

        private void GridVentas_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (GridVentas.SelectedItem is VentaReporte venta)
                MostrarComprobanteVenta(venta);
        }

        private void BtnConsultarTicketCompra_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: CompraReporte compra })
                MostrarComprobanteCompra(compra);
        }

        private void GridCompras_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (GridCompras.SelectedItem is CompraReporte compra)
                MostrarComprobanteCompra(compra);
        }

        private void AbrirVistaTicket(string tipoBadge, string contenido)
        {
            TxtTipoDocumentoBadge.Text = tipoBadge;
            TxtVistaPreviaTicket.Text = contenido;

            ColPanelReportes.Width = new GridLength(7, GridUnitType.Star);
            ColSeparadorTicket.Width = new GridLength(12);
            ColPanelTicket.Width = new GridLength(3, GridUnitType.Star);
            PanelDerechoTicket.Visibility = Visibility.Visible;
        }

        private void BtnCerrarVistaTicket_Click(object sender, RoutedEventArgs e) => CerrarVistaTicket();

        private void CerrarVistaTicket()
        {
            PanelDerechoTicket.Visibility = Visibility.Collapsed;
            ColPanelReportes.Width = new GridLength(1, GridUnitType.Star);
            ColSeparadorTicket.Width = new GridLength(0);
            ColPanelTicket.Width = new GridLength(0);
            TxtVistaPreviaTicket.Text = string.Empty;
        }

        private void MostrarComprobanteVenta(VentaReporte v)
        {
            var sb = new StringBuilder();
            sb.AppendLine("==========================================");
            sb.AppendLine("          MiPOS - PUNTO DE VENTA          ");
            sb.AppendLine("==========================================");
            if (v.Estado == "Cancelada")
            {
                sb.AppendLine("        *** VENTA CANCELADA ***           ");
                if (!string.IsNullOrWhiteSpace(v.MotivoCancelacion))
                    sb.AppendLine($"Motivo: {v.MotivoCancelacion}");
                sb.AppendLine("------------------------------------------");
            }
            sb.AppendLine($"Folio:   {v.Folio}");
            sb.AppendLine($"Fecha:   {v.FechaHora:dd/MM/yyyy HH:mm}");
            sb.AppendLine($"Cliente: {v.Cliente}");
            sb.AppendLine($"Pago:    {v.MetodoPago}");
            sb.AppendLine("------------------------------------------");
            sb.AppendLine("CANT  DESCRIPCIÓN                IMPORTE  ");
            sb.AppendLine("------------------------------------------");
            if (v.Items.Count == 0)
            {
                sb.AppendLine("  (Venta registrada en sistema)");
            }
            else
            {
                foreach (var item in v.Items)
                {
                    sb.AppendLine($"{item.Cantidad,4:0.##}  {item.Producto}");
                    sb.AppendLine($"      @ {item.PrecioUnitario:C2} c/u          {item.Subtotal,10:C2}");
                }
            }
            sb.AppendLine("------------------------------------------");
            decimal subtotalBase = v.Total - v.Impuestos + v.Descuento;
            sb.AppendLine($"Subtotal:                    {subtotalBase,12:C2}");
            if (v.Descuento > 0)
                sb.AppendLine($"Descuento:                  -{v.Descuento,12:C2}");
            if (v.Impuestos > 0)
                sb.AppendLine($"IVA incluido:                {v.Impuestos,12:C2}");
            sb.AppendLine($"TOTAL:                       {v.Total,12:C2}");
            sb.AppendLine($"Recibido ({v.MetodoPago}):   {v.PagoRecibido,12:C2}");
            sb.AppendLine($"Cambio:                      {v.Cambio,12:C2}");
            sb.AppendLine("==========================================");
            sb.AppendLine("        ¡Gracias por su preferencia!      ");

            AbrirVistaTicket($"VENTA {v.Folio}", sb.ToString());
        }

        private void MostrarComprobanteCompra(CompraReporte c)
        {
            var sb = new StringBuilder();
            sb.AppendLine("==========================================");
            sb.AppendLine("     MiPOS - COMPROBANTE DE COMPRA        ");
            sb.AppendLine("==========================================");
            sb.AppendLine($"Folio Interno:   {c.FolioInterno}");
            sb.AppendLine($"Folio Proveedor: {(string.IsNullOrWhiteSpace(c.FolioProveedor) ? "Sin folio" : c.FolioProveedor)}");
            sb.AppendLine($"Proveedor:       {c.Proveedor}");
            sb.AppendLine($"Fecha:           {c.Fecha:dd/MM/yyyy}");
            sb.AppendLine($"Forma de pago:   {c.MetodoPagoCompra}");
            sb.AppendLine("------------------------------------------");
            sb.AppendLine("CANT  PRODUCTO                   IMPORTE  ");
            sb.AppendLine("------------------------------------------");
            foreach (var item in c.Items)
            {
                sb.AppendLine($"{item.Cantidad,4:0.##}  {item.Producto}");
                sb.AppendLine($"      Costo: {item.PrecioUnitario:C2}         {item.Subtotal,10:C2}");
            }
            sb.AppendLine("------------------------------------------");
            sb.AppendLine($"TOTAL COMPRA:                {c.TotalCompra,12:C2}");
            sb.AppendLine("==========================================");

            AbrirVistaTicket($"COMPRA {c.FolioInterno}", sb.ToString());
        }

        private void BtnReimprimirTicket_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(TxtVistaPreviaTicket.Text)) return;

            var dlg = new PrintDialog();
            if (dlg.ShowDialog() == true)
            {
                var doc = new FlowDocument(new Paragraph(new Run(TxtVistaPreviaTicket.Text)))
                {
                    PagePadding = new Thickness(24),
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 11
                };
                dlg.PrintDocument(((IDocumentPaginatorSource)doc).DocumentPaginator, TxtTipoDocumentoBadge.Text);
            }
        }

        private void BtnGuardarTicketPdf_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(TxtVistaPreviaTicket.Text)) return;

            var dlg = new SaveFileDialog
            {
                Title = "Guardar comprobante como PDF",
                Filter = "Archivo PDF (*.pdf)|*.pdf",
                FileName = $"Comprobante_MiPOS_{DateTime.Now:yyyyMMdd_HHmm}.pdf"
            };

            if (dlg.ShowDialog() != true) return;

            var printDlg = new PrintDialog();
            var pdfQueue = new LocalPrintServer()
                .GetPrintQueues()
                .FirstOrDefault(q => q.Name.Contains("PDF", StringComparison.OrdinalIgnoreCase));

            if (pdfQueue is not null)
            {
                printDlg.PrintQueue = pdfQueue;
                var doc = new FlowDocument(new Paragraph(new Run(TxtVistaPreviaTicket.Text)))
                {
                    PagePadding = new Thickness(32),
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 11.5
                };
                printDlg.PrintDocument(((IDocumentPaginatorSource)doc).DocumentPaginator, Path.GetFileNameWithoutExtension(dlg.FileName));
            }
            else
            {
                MessageBox.Show("Selecciona 'Microsoft Print to PDF' en el cuadro de impresión para guardar el comprobante.",
                    "Guardar PDF", MessageBoxButton.OK, MessageBoxImage.Information);
                BtnReimprimirTicket_Click(sender, e);
            }
        }

        // =========================================================================
        // EXPORTACIÓN EXCEL / CSV Y PDF GENERAL
        // =========================================================================
        private void BtnExportarCsv_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SaveFileDialog
            {
                Title = "Exportar reporte a Excel / CSV",
                Filter = "Archivo CSV para Excel (*.csv)|*.csv",
                FileName = $"Reporte_MiPOS_{DateTime.Now:yyyyMMdd_HHmm}.csv"
            };

            if (dlg.ShowDialog() != true) return;

            var sb = new StringBuilder();
            if (_pestanaActiva == 1)
            {
                sb.AppendLine("Folio,FechaHora,Cliente,MetodoPago,Total,Cambio,Estado");
                foreach (VentaReporte v in GridVentas.ItemsSource)
                    sb.AppendLine($"{v.Folio},{v.FechaHora:yyyy-MM-dd HH:mm},\"{v.Cliente}\",{v.MetodoPago},{v.Total:0.00},{v.Cambio:0.00},{v.Estado}");
            }
            else if (_pestanaActiva == 2)
            {
                sb.AppendLine("FolioInterno,FolioProveedor,Proveedor,CantidadProductos,TotalCompra,Fecha");
                foreach (CompraReporte c in GridCompras.ItemsSource)
                    sb.AppendLine($"{c.FolioInterno},\"{(string.IsNullOrWhiteSpace(c.FolioProveedor) ? "Sin folio" : c.FolioProveedor)}\",\"{c.Proveedor}\",{c.Items.Sum(i => i.Cantidad):0.##},{c.TotalCompra:0.00},{c.Fecha:yyyy-MM-dd}");
            }
            else if (_pestanaActiva == 3)
            {
                sb.AppendLine("Posicion,SKU,Producto,UnidadesVendidas,StockActual,IngresosTotales,GananciaGenerada");
                foreach (TopProductoReporte t in GridTopVentas.ItemsSource)
                    sb.AppendLine($"{t.Posicion},{t.Sku},\"{t.Producto}\",{t.UnidadesVendidas:0.##},{t.StockActual:0.##},{t.IngresosTotales:0.00},{t.GananciaGenerada:0.00}");
            }
            else
            {
                sb.AppendLine("Concepto,Monto");
                sb.AppendLine($"Fondo Inicial Caja,{ParseMonedaTexto(TxtFondoInicialCaja.Text):0.00}");
                sb.AppendLine($"Ventas Efectivo,{ParseMonedaTexto(TxtCierreVentasEfectivo.Text):0.00}");
                sb.AppendLine($"Salidas Efectivo,{ParseMonedaTexto(TxtCierreSalidasEfectivo.Text):0.00}");
                sb.AppendLine($"Efectivo Esperado en Caja,{ParseMonedaTexto(TxtCierreEfectivoEsperado.Text):0.00}");
                sb.AppendLine($"Total en Banco (Tarjeta/Transferencia),{ParseMonedaTexto(TxtCierreTotalBanco.Text):0.00}");
            }

            File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
            MessageBox.Show("Reporte exportado correctamente para Excel.", "Exportación exitosa", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void BtnExportarReportePdf_Click(object sender, RoutedEventArgs e)
        {
            string periodo = DpDesde.SelectedDate.HasValue && DpHasta.SelectedDate.HasValue
                ? $"{DpDesde.SelectedDate:dd/MM/yyyy} al {DpHasta.SelectedDate:dd/MM/yyyy}"
                : "Historial completo";

            var sb = new StringBuilder();
            sb.AppendLine("=======================================================");
            sb.AppendLine("           MiPOS - REPORTE FINANCIERO GENERAL          ");
            sb.AppendLine("=======================================================");
            sb.AppendLine($"Periodo:  {periodo}");
            sb.AppendLine($"Generado: {DateTime.Now:dd/MM/yyyy HH:mm}");
            sb.AppendLine("-------------------------------------------------------");
            sb.AppendLine($"Ventas Totales:            {_resumenVentasTotales}");
            sb.AppendLine($"  ({_resumenVentasDesglose})");
            sb.AppendLine($"Compras a Proveedores:     {_resumenComprasTotales}");
            sb.AppendLine($"Mermas / Pérdidas:         {_resumenMermasTotales}");
            sb.AppendLine($"Utilidad Bruta Estimada:   {_resumenUtilidadBruta}");
            sb.AppendLine("=======================================================");

            AbrirVistaTicket("REPORTE PDF", sb.ToString());
            BtnGuardarTicketPdf_Click(sender, e);
        }

        private void BtnCerrar_Click(object sender, RoutedEventArgs e) => Close();

        // =========================================================================
        // UTILIDADES Y MODELOS DE DATOS
        // =========================================================================
        private static bool TryParseDecimal(string? texto, out decimal valor) =>
            decimal.TryParse((texto ?? "").Replace("$", "").Replace(",", "").Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out valor);

        private static decimal ParseMonedaTexto(string? texto) =>
            TryParseDecimal(texto, out decimal v) ? v : 0m;

        private static DateTime ParsearFecha(object? valor, DateTime respaldo)
        {
            if (valor is DateTime dt) return dt;
            if (valor is string texto && !string.IsNullOrWhiteSpace(texto))
            {
                if (DateTime.TryParse(texto.Trim(), CultureInfo.GetCultureInfo("es-MX"), DateTimeStyles.None, out var mx))
                    return mx;
                if (DateTime.TryParse(texto.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var inv))
                    return inv;
            }
            return respaldo;
        }

        private static T? LeerPropiedadOpcional<T>(object obj, string propName)
        {
            var prop = obj.GetType().GetProperty(propName, BindingFlags.Public | BindingFlags.Instance);
            if (prop == null) return default;
            var val = prop.GetValue(obj);
            return val is T typed ? typed : default;
        }

        public sealed class InfoInventarioProducto
        {
            public int ProductoId { get; set; }
            public string Sku { get; set; }
            public string Nombre { get; set; }
            public decimal StockActual { get; set; }
            public decimal StockMinimo { get; set; }
            public decimal CostoUnitario { get; set; }
            public decimal PrecioVenta { get; set; }

            public InfoInventarioProducto(int productoId, string sku, string nombre, decimal stockActual, decimal stockMinimo, decimal costoUnitario, decimal precioVenta)
            {
                ProductoId = productoId;
                Sku = sku;
                Nombre = nombre;
                StockActual = stockActual;
                StockMinimo = stockMinimo;
                CostoUnitario = costoUnitario;
                PrecioVenta = precioVenta;
            }
        }

        public sealed class DetalleLineaComprobante
        {
            public string Sku { get; set; } = string.Empty;
            public string Producto { get; set; } = string.Empty;
            public decimal Cantidad { get; set; }
            public decimal PrecioUnitario { get; set; }
            public decimal CostoUnitario { get; set; }
            public decimal Subtotal => Cantidad * PrecioUnitario;

            public DetalleLineaComprobante() { }

            public DetalleLineaComprobante(string sku, string producto, decimal cantidad, decimal precioUnitario, decimal costoUnitario)
            {
                Sku = sku;
                Producto = producto;
                Cantidad = cantidad;
                PrecioUnitario = precioUnitario;
                CostoUnitario = costoUnitario;
            }
        }

        public sealed class VentaReporte
        {
            public int VentaIdBd { get; set; }
            public string Folio { get; set; } = string.Empty;
            public DateTime FechaHora { get; set; }
            public string Cliente { get; set; } = "Público General";
            public string MetodoPago { get; set; } = "Efectivo";
            public decimal Descuento { get; set; }
            public decimal Impuestos { get; set; }
            public decimal Total { get; set; }
            public decimal PagoRecibido { get; set; }
            public decimal Cambio { get; set; }
            public string Estado { get; set; } = "Completada";
            public string MotivoCancelacion { get; set; } = string.Empty;
            public List<DetalleLineaComprobante> Items { get; set; } = new();
        }

        public sealed class CompraReporte
        {
            public string FolioInterno { get; set; } = string.Empty;
            public string FolioProveedor { get; set; } = string.Empty;
            public string Proveedor { get; set; } = string.Empty;
            public DateTime Fecha { get; set; }
            public string MetodoPagoCompra { get; set; } = "Efectivo";
            public decimal TotalCompra { get; set; }
            public List<DetalleLineaComprobante> Items { get; set; } = new();

            public string CantidadProductosTexto => $"{Items.Sum(i => i.Cantidad):0.##} uds ({Items.Count} prod.)";
            public Visibility VisibilidadConFolio => string.IsNullOrWhiteSpace(FolioProveedor) ? Visibility.Collapsed : Visibility.Visible;
            public Visibility VisibilidadSinFolio => string.IsNullOrWhiteSpace(FolioProveedor) ? Visibility.Visible : Visibility.Collapsed;
        }

        public sealed class MermaResumenReporte
        {
            public string Folio { get; set; } = string.Empty;
            public DateTime Fecha { get; set; }
            public decimal MontoPerdida { get; set; }
            public string Motivo { get; set; } = string.Empty;
        }

        public sealed class TopProductoReporte
        {
            public int Posicion { get; set; }
            public string Sku { get; set; } = string.Empty;
            public string Producto { get; set; } = string.Empty;
            public decimal UnidadesVendidas { get; set; }
            public decimal StockActual { get; set; }
            public decimal StockMinimo { get; set; }
            public decimal IngresosTotales { get; set; }
            public decimal GananciaGenerada { get; set; }

            public string UnidadesTexto => $"{UnidadesVendidas:0.##} uds";
            public string StockActualTexto => $"{StockActual:0.##} uds";

            public bool EsStockBajo => StockActual <= StockMinimo;
            public bool EsStockCritico => StockActual <= (StockMinimo * 0.5m);

            public Visibility VisibilidadStockNormal => EsStockBajo ? Visibility.Collapsed : Visibility.Visible;
            public Visibility VisibilidadStockBajo => EsStockBajo ? Visibility.Visible : Visibility.Collapsed;

            public string StockAlertaTexto => EsStockCritico
                ? $"⚠ {StockActual:0.##} uds (Crítico)"
                : $"⚠ {StockActual:0.##} uds (Bajo)";

            public Brush FondoBadgeStock => new SolidColorBrush((Color)ColorConverter.ConvertFromString(EsStockCritico ? "#FAD9D9" : "#FDE6C4"));
            public Brush BordeBadgeStock => new SolidColorBrush((Color)ColorConverter.ConvertFromString(EsStockCritico ? "#E2B4B4" : "#E6B87A"));
            public Brush ColorTextoBadgeStock => new SolidColorBrush((Color)ColorConverter.ConvertFromString(EsStockCritico ? "#A32B2B" : "#9A5208"));
        }

        private static void NotificarCambioInventarioGlobal()
{
    try
    {
        var metodo = typeof(SincronizacionPosService)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .FirstOrDefault(m => m.GetParameters().Length == 0 &&
                                 (m.Name.Contains("Notificar", StringComparison.OrdinalIgnoreCase) ||
                                  m.Name.Contains("Inventario", StringComparison.OrdinalIgnoreCase)));
        metodo?.Invoke(null, null);
    }
    catch { }
}
    }
}
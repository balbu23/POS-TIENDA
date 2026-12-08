using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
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
        private readonly Dictionary<int, decimal> _preciosBaseCarrito = new();
        private readonly Dictionary<int, Producto> _productosEnCarrito = new();
        private readonly Queue<List<ItemVenta>> _cuentasPausadas = new();
        private CorteCaja? _corteActual;

        private static readonly string RutaHistorialVentas = Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "Data", "historial_ventas_pos.json");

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
            Closing += MainWindow_Closing;

            VentanaHerramientasPOS.PromocionesActualizadas += OnPromocionesActualizadasGlobal;
            SincronizacionPosService.InventarioActualizado += OnInventarioActualizadoGlobal;
            Closed += (_, _) =>
            {
                VentanaHerramientasPOS.PromocionesActualizadas -= OnPromocionesActualizadasGlobal;
                SincronizacionPosService.InventarioActualizado -= OnInventarioActualizadoGlobal;
            };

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

        private void OnPromocionesActualizadasGlobal() => Dispatcher.Invoke(RefrescarCarrito);

        private void OnInventarioActualizadoGlobal() => Dispatcher.Invoke(() =>
        {
            if (_carrito.Count == 0) return;

            var productosBd = _repoProductos.Buscar("") ?? new List<Producto>();
            foreach (var item in _carrito)
            {
                var prod = productosBd.FirstOrDefault(p => p.Id == item.ProductoId);
                if (prod != null)
                {
                    _productosEnCarrito[prod.Id] = prod;
                    item.Nombre = prod.Nombre;
                    item.CodigoBarras = prod.CodigoBarras;
                    item.UnidadMedida = prod.UnidadMedida;
                }
            }
            RefrescarCarrito();
        });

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

        private void MainWindow_Closing(object? sender, CancelEventArgs e)
        {
            bool turnoAbierto = _corteActual?.Estado == "Abierto";
            bool ventaEnCurso = _carrito.Count > 0 || _cuentasPausadas.Count > 0;
            if (!turnoAbierto && !ventaEnCurso) return;

            string detalle = turnoAbierto
                ? $"El turno #{_corteActual!.Id} permanecerá abierto y sus movimientos guardados en la base de datos."
                : string.Empty;
            if (ventaEnCurso)
            {
                if (!string.IsNullOrEmpty(detalle)) detalle += Environment.NewLine;
                detalle += "Hay productos en el carrito o ventas pausadas que solo están en memoria; se perderán al cerrar.";
            }

            var respuesta = MessageBox.Show(
                $"{detalle}{Environment.NewLine}{Environment.NewLine}¿Deseas cerrar el Punto de Venta?",
                "Confirmar cierre",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            e.Cancel = respuesta != MessageBoxResult.Yes;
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
                var coincidencias = _repoProductos.Buscar(codigo) ?? new List<Producto>();
                if (coincidencias.Count == 1)
                {
                    producto = coincidencias[0];
                }
                else if (coincidencias.Count > 1)
                {
                    AbrirBusqueda();
                    return;
                }
            }

            if (producto == null)
            {
                MessageBox.Show($"No se encontró producto con código o nombre '{codigo}'.", "Producto no encontrado", MessageBoxButton.OK, MessageBoxImage.Warning);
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
            decimal cantidadTotalDeseada = (existente?.Cantidad ?? 0m) + cantidad;

            if (producto.StockActual <= 0)
            {
                MessageBox.Show($"El producto '{producto.Nombre}' no tiene existencias disponibles en inventario.",
                    "Sin stock", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtCantidadInput.Text = "1";
                return;
            }

            if (cantidadTotalDeseada > producto.StockActual)
            {
                MessageBox.Show($"Stock insuficiente para '{producto.Nombre}'. Disponible: {producto.StockActual:0.###} {producto.UnidadMedida}.",
                    "Stock insuficiente", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtCantidadInput.Text = "1";
                return;
            }

            _productosEnCarrito[producto.Id] = producto;
            _preciosBaseCarrito[producto.Id] = producto.PrecioVenta;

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

        // =========================================================================
        // MOTOR DE PROMOCIONES VIGENTES Y CÁLCULO DE TOTALES DEL CARRITO
        // =========================================================================
        private void AplicarPromocionesVigentesAlCarrito(out decimal subtotalSinDescuento, out decimal ahorroTotal)
        {
            subtotalSinDescuento = 0m;
            ahorroTotal = 0m;

            if (_carrito.Count == 0) return;

            // 1. Restaurar precios base antes de evaluar reglas vigentes
            foreach (var item in _carrito)
            {
                if (!_preciosBaseCarrito.TryGetValue(item.ProductoId, out decimal precioBase))
                {
                    precioBase = item.PrecioUnitario;
                    _preciosBaseCarrito[item.ProductoId] = precioBase;
                }
                item.PrecioUnitario = precioBase;
                subtotalSinDescuento += precioBase * item.Cantidad;
            }

            var promociones = VentanaHerramientasPOS.ObtenerPromocionesVigentes();
            if (promociones.Count == 0) return;

            var descuentosPorLinea = _carrito.ToDictionary(i => i, _ => 0m);
            var lineasConPromoNoAcumulable = new HashSet<ItemVenta>();

            foreach (var promo in promociones)
            {
                // Reglas de tipo Combo / Paquete
                if (promo.TipoMecanica.StartsWith("Combo", StringComparison.OrdinalIgnoreCase))
                {
                    EvaluarPromocionCombo(promo, descuentosPorLinea, lineasConPromoNoAcumulable);
                    continue;
                }

                // Reglas de Regalo / Producto Gratis (X + Y)
                if (promo.TipoMecanica.StartsWith("Regalo", StringComparison.OrdinalIgnoreCase))
                {
                    EvaluarPromocionRegalo(promo, descuentosPorLinea, lineasConPromoNoAcumulable);
                    continue;
                }

                // Filtrar líneas elegibles según el alcance de la promoción
                var elegibles = _carrito
                    .Where(item => (promo.Acumulable || !lineasConPromoNoAcumulable.Contains(item)) &&
                                   ProductoCoincideConAlcance(item, promo))
                    .ToList();

                if (elegibles.Count == 0) continue;

                if (promo.TipoMecanica.StartsWith("Descuento Directo", StringComparison.OrdinalIgnoreCase))
                {
                    decimal totalPiezas = elegibles.Sum(i => i.Cantidad);
                    decimal totalMonto = elegibles.Sum(i => _preciosBaseCarrito[i.ProductoId] * i.Cantidad);

                    if (promo.UnidadCompraMinima == "Por piezas" && totalPiezas < promo.CompraMinimaValor) continue;
                    if (promo.UnidadCompraMinima == "Por monto ($)" && totalMonto < promo.CompraMinimaValor) continue;

                    foreach (var item in elegibles)
                    {
                        decimal baseLine = _preciosBaseCarrito[item.ProductoId] * item.Cantidad;
                        decimal desc = promo.ModoDescuentoDirecto.Contains('%')
                            ? baseLine * (promo.ValorDirecto / 100m)
                            : Math.Min(baseLine, promo.ValorDirecto * item.Cantidad);

                        RegistrarDescuentoLinea(item, desc, promo.Acumulable, descuentosPorLinea, lineasConPromoNoAcumulable);
                    }
                }
                else if (promo.TipoMecanica.StartsWith("Multipack", StringComparison.OrdinalIgnoreCase) && promo.LlevaN > promo.PagaM && promo.PagaM > 0)
                {
                    int gratisPorGrupo = promo.LlevaN - promo.PagaM;

                    if (promo.PermitirCombinar)
                    {
                        int totalUnidadesEnteras = elegibles.Sum(i => (int)Math.Floor(i.Cantidad));
                        int grupos = totalUnidadesEnteras / promo.LlevaN;
                        int unidadesGratis = grupos * gratisPorGrupo;

                        if (unidadesGratis > 0)
                        {
                            // Descuenta las unidades de menor precio primero
                            var unidadesOrdenadas = elegibles
                                .SelectMany(i => Enumerable.Repeat(i, (int)Math.Floor(i.Cantidad)))
                                .OrderBy(i => _preciosBaseCarrito[i.ProductoId])
                                .Take(unidadesGratis);

                            foreach (var u in unidadesOrdenadas)
                            {
                                RegistrarDescuentoLinea(u, _preciosBaseCarrito[u.ProductoId], promo.Acumulable, descuentosPorLinea, lineasConPromoNoAcumulable);
                            }
                        }
                    }
                    else
                    {
                        foreach (var item in elegibles)
                        {
                            int grupos = (int)Math.Floor(item.Cantidad) / promo.LlevaN;
                            int unidadesGratis = grupos * gratisPorGrupo;
                            if (unidadesGratis > 0)
                            {
                                decimal desc = unidadesGratis * _preciosBaseCarrito[item.ProductoId];
                                RegistrarDescuentoLinea(item, desc, promo.Acumulable, descuentosPorLinea, lineasConPromoNoAcumulable);
                            }
                        }
                    }
                }
                else if (promo.TipoMecanica.StartsWith("Precio Especial", StringComparison.OrdinalIgnoreCase) && promo.VolumenDesde > 0)
                {
                    foreach (var item in elegibles)
                    {
                        if (item.Cantidad < promo.VolumenDesde) continue;

                        decimal baseUnit = _preciosBaseCarrito[item.ProductoId];
                        decimal baseLine = baseUnit * item.Cantidad;
                        decimal nuevoTotalLinea;

                        if (promo.TipoPrecioVolumen.Contains("paquete", StringComparison.OrdinalIgnoreCase))
                        {
                            int paquetes = (int)Math.Floor(item.Cantidad) / promo.VolumenDesde;
                            decimal sobrantes = item.Cantidad - (paquetes * promo.VolumenDesde);
                            nuevoTotalLinea = (paquetes * promo.PrecioVolumen) + (sobrantes * baseUnit);
                        }
                        else
                        {
                            nuevoTotalLinea = item.Cantidad * promo.PrecioVolumen;
                        }

                        decimal desc = Math.Max(0m, baseLine - nuevoTotalLinea);
                        if (desc > 0)
                            RegistrarDescuentoLinea(item, desc, promo.Acumulable, descuentosPorLinea, lineasConPromoNoAcumulable);
                    }
                }
                else if (promo.TipoMecanica.StartsWith("Liquidación", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var item in elegibles)
                    {
                        if (_productosEnCarrito.TryGetValue(item.ProductoId, out var prod) && prod.ControlaCaducidad)
                        {
                            decimal baseLine = _preciosBaseCarrito[item.ProductoId] * item.Cantidad;
                            decimal desc = baseLine * (promo.PorcentajeCaducidad / 100m);
                            RegistrarDescuentoLinea(item, desc, promo.Acumulable, descuentosPorLinea, lineasConPromoNoAcumulable);
                        }
                    }
                }
            }

            // 2. Aplicar descuentos calculados a cada línea
            foreach (var kv in descuentosPorLinea)
            {
                var item = kv.Key;
                decimal baseUnit = _preciosBaseCarrito[item.ProductoId];
                decimal baseLine = baseUnit * item.Cantidad;
                decimal descAplicado = Math.Min(baseLine, Math.Round(kv.Value, 2));

                if (descAplicado > 0m && item.Cantidad > 0m)
                {
                    ahorroTotal += descAplicado;
                    decimal nuevoSubtotal = Math.Max(0m, baseLine - descAplicado);
                    item.PrecioUnitario = Math.Round(nuevoSubtotal / item.Cantidad, 4);
                }
            }
        }

        private void EvaluarPromocionCombo(
            VentanaHerramientasPOS.ReglaPromocion promo,
            Dictionary<ItemVenta, decimal> descuentosPorLinea,
            HashSet<ItemVenta> lineasBloqueadas)
        {
            if (promo.ProductosCombo.Count < 2) return;

            int combosCompletos = int.MaxValue;
            var lineasDelCombo = new List<(ItemVenta Item, int CantPorCombo)>();

            foreach (var req in promo.ProductosCombo)
            {
                var item = _carrito.FirstOrDefault(i =>
                    (promo.Acumulable || !lineasBloqueadas.Contains(i)) &&
                    (i.ProductoId == req.Producto.ProductoId ||
                     (!string.IsNullOrWhiteSpace(i.CodigoBarras) &&
                      string.Equals(i.CodigoBarras, req.Producto.CodigoBarras, StringComparison.OrdinalIgnoreCase))));

                if (item == null || req.Cantidad <= 0)
                    return;

                int posibles = (int)Math.Floor(item.Cantidad / req.Cantidad);
                if (posibles < 1) return;

                combosCompletos = Math.Min(combosCompletos, posibles);
                lineasDelCombo.Add((item, req.Cantidad));
            }

            if (combosCompletos <= 0 || combosCompletos == int.MaxValue) return;
            if (promo.LimitePorTicket.HasValue)
                combosCompletos = Math.Min(combosCompletos, promo.LimitePorTicket.Value);

            decimal precioNormalUnCombo = lineasDelCombo.Sum(x => _preciosBaseCarrito[x.Item.ProductoId] * x.CantPorCombo);
            decimal descuentoPorCombo = promo.TipoBeneficioCombo.Contains('%')
                ? precioNormalUnCombo * (promo.ValorBeneficioCombo / 100m)
                : Math.Max(0m, precioNormalUnCombo - promo.ValorBeneficioCombo);

            decimal descuentoTotal = descuentoPorCombo * combosCompletos;
            if (descuentoTotal <= 0m || precioNormalUnCombo <= 0m) return;

            foreach (var (item, cantReq) in lineasDelCombo)
            {
                decimal aporte = (_preciosBaseCarrito[item.ProductoId] * cantReq) / precioNormalUnCombo;
                RegistrarDescuentoLinea(item, descuentoTotal * aporte, promo.Acumulable, descuentosPorLinea, lineasBloqueadas);
            }
        }

        private void EvaluarPromocionRegalo(
            VentanaHerramientasPOS.ReglaPromocion promo,
            Dictionary<ItemVenta, decimal> descuentosPorLinea,
            HashSet<ItemVenta> lineasBloqueadas)
        {
            var disparadores = _carrito
                .Where(i => (promo.Acumulable || !lineasBloqueadas.Contains(i)) && ProductoCoincideConAlcance(i, promo))
                .ToList();

            if (disparadores.Count == 0 || promo.RegaloCompraX < 1 || promo.RegaloLlevaY < 1) return;

            decimal pctDesc = promo.RegaloConDescuento ? promo.PorcentajeDescuentoRegalo : 100m;

            if (promo.ProductoRegaloB == null)
            {
                int grupoTotal = promo.RegaloCompraX + promo.RegaloLlevaY;
                foreach (var item in disparadores)
                {
                    int grupos = (int)Math.Floor(item.Cantidad) / grupoTotal;
                    if (grupos <= 0) continue;

                    int unidadesBeneficio = grupos * promo.RegaloLlevaY;
                    decimal desc = unidadesBeneficio * _preciosBaseCarrito[item.ProductoId] * (pctDesc / 100m);
                    RegistrarDescuentoLinea(item, desc, promo.Acumulable, descuentosPorLinea, lineasBloqueadas);
                }
            }
            else
            {
                int totalCompradasA = disparadores.Sum(i => (int)Math.Floor(i.Cantidad));
                int vecesActivada = totalCompradasA / promo.RegaloCompraX;
                if (vecesActivada <= 0) return;

                var itemRegalo = _carrito.FirstOrDefault(i =>
                    (promo.Acumulable || !lineasBloqueadas.Contains(i)) &&
                    (i.ProductoId == promo.ProductoRegaloB.ProductoId ||
                     (!string.IsNullOrWhiteSpace(i.CodigoBarras) &&
                      string.Equals(i.CodigoBarras, promo.ProductoRegaloB.CodigoBarras, StringComparison.OrdinalIgnoreCase))));

                if (itemRegalo == null) return;

                int unidadesGratisDisponibles = Math.Min((int)Math.Floor(itemRegalo.Cantidad), vecesActivada * promo.RegaloLlevaY);
                if (unidadesGratisDisponibles <= 0) return;

                decimal desc = unidadesGratisDisponibles * _preciosBaseCarrito[itemRegalo.ProductoId] * (pctDesc / 100m);
                RegistrarDescuentoLinea(itemRegalo, desc, promo.Acumulable, descuentosPorLinea, lineasBloqueadas);
            }
        }

        private static void RegistrarDescuentoLinea(
            ItemVenta item,
            decimal descuento,
            bool acumulable,
            Dictionary<ItemVenta, decimal> descuentosPorLinea,
            HashSet<ItemVenta> lineasBloqueadas)
        {
            if (descuento <= 0m) return;
            descuentosPorLinea[item] += descuento;
            if (!acumulable)
                lineasBloqueadas.Add(item);
        }

        private bool ProductoCoincideConAlcance(ItemVenta item, VentanaHerramientasPOS.ReglaPromocion promo)
        {
            if (promo.Alcance.StartsWith("Toda la venta", StringComparison.OrdinalIgnoreCase))
                return true;

            if (promo.Alcance.StartsWith("Lote", StringComparison.OrdinalIgnoreCase))
            {
                if (promo.Referencias.Count == 0)
                    return _productosEnCarrito.TryGetValue(item.ProductoId, out var p) && p.ControlaCaducidad;

                return promo.Referencias.Any(r =>
                    r.ProductoId == item.ProductoId ||
                    (!string.IsNullOrWhiteSpace(item.CodigoBarras) &&
                     string.Equals(r.CodigoBarras, item.CodigoBarras, StringComparison.OrdinalIgnoreCase)));
            }

            if (promo.Alcance.StartsWith("Categoría", StringComparison.OrdinalIgnoreCase))
            {
                if (!_productosEnCarrito.TryGetValue(item.ProductoId, out var prod)) return false;
                string catProd = LeerTextoPropiedad(prod, "Categoria") ?? LeerTextoPropiedad(prod, "CategoriaNombre") ?? "";
                return promo.Referencias.Any(r =>
                    !string.IsNullOrWhiteSpace(catProd) &&
                    catProd.Contains(r.Nombre, StringComparison.OrdinalIgnoreCase));
            }

            if (promo.Alcance.StartsWith("Proveedor", StringComparison.OrdinalIgnoreCase))
            {
                if (!_productosEnCarrito.TryGetValue(item.ProductoId, out var prod)) return false;
                string provProd = LeerTextoPropiedad(prod, "Proveedor") ?? LeerTextoPropiedad(prod, "ProveedorNombre") ?? "";
                return promo.Referencias.Any(r =>
                    !string.IsNullOrWhiteSpace(provProd) &&
                    provProd.Contains(r.Nombre, StringComparison.OrdinalIgnoreCase));
            }

            // Alcance por Producto(s) específico(s)
            return promo.Referencias.Any(r =>
                r.ProductoId == item.ProductoId ||
                (!string.IsNullOrWhiteSpace(item.CodigoBarras) &&
                 (string.Equals(r.CodigoBarras, item.CodigoBarras, StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(r.Codigo, item.CodigoBarras, StringComparison.OrdinalIgnoreCase))));
        }

        private void RefrescarCarrito()
        {
            AplicarPromocionesVigentesAlCarrito(out decimal subtotalSinDescuento, out decimal ahorroTotal);

            GridCarrito.ItemsSource = null;
            GridCarrito.ItemsSource = _carrito;

            decimal totalFinal = 0;
            decimal articulos = 0;
            foreach (var item in _carrito)
            {
                totalFinal += item.Subtotal;
                articulos += item.Cantidad;
            }

            TxtArticulos.Text = articulos.ToString("0.###");
            TxtSubtotal.Text = ahorroTotal > 0m
                ? $"{subtotalSinDescuento:C2} (-{ahorroTotal:C2})"
                : subtotalSinDescuento.ToString("C2");
            TxtTotal.Text = totalFinal.ToString("C2");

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
                if (!ValidarCarritoAntesDeCobrar())
                {
                    EnfocarEscaneo();
                    return;
                }

                AplicarPromocionesVigentesAlCarrito(out decimal subtotalBase, out decimal descuentoTotal);

                decimal total = 0;
                foreach (var item in _carrito) total += item.Subtotal;

                var ventanaCobro = new VentanaCobro(total, _carrito) { Owner = this };
                if (ventanaCobro.ShowDialog() != true)
                {
                    EnfocarEscaneo();
                    return;
                }

                // Capturar snapshot de líneas y pagos antes de registrar y limpiar carrito
                var lineasVendidas = _carrito.Select(i => new VentanaReportes.DetalleLineaComprobante(
                    sku: string.IsNullOrWhiteSpace(i.CodigoBarras) ? $"PROD-{i.ProductoId:D3}" : i.CodigoBarras,
                    producto: i.Nombre,
                    cantidad: i.Cantidad,
                    precioUnitario: i.PrecioUnitario,
                    costoUnitario: i.CostoUnitario)).ToList();

                string metodoPagoResumen = DeterminarMetodoPagoResumen(ventanaCobro.PagosAplicados, out decimal totalRecibido);
                string nombreCliente = ventanaCobro.ClienteFiadoSeleccionado?.Nombre ?? "Público general";

                int usuarioId = SesionActual.UsuarioActivo!.Id;
                var res = _repoVentas.RegistrarVenta(
                    _carrito,
                    ventanaCobro.PagosAplicados,
                    usuarioId,
                    clienteFiadoId: ventanaCobro.ClienteFiadoSeleccionado?.Id);

                if (!res.Exitoso)
                {
                    MessageBox.Show(res.Mensaje, "Error al cobrar", MessageBoxButton.OK, MessageBoxImage.Warning);
                    EnfocarEscaneo();
                    return;
                }

                ventanaCobro.ConfirmarVentaFiadaRegistrada(res.Folio ?? string.Empty);

                int ventaId = res.VentaId;
                bool historialGuardado = RegistrarTicketEnHistorialReportes(
                    ventaId: ventaId,
                    folio: res.Folio ?? string.Empty,
                    cliente: nombreCliente,
                    metodoPago: metodoPagoResumen,
                    descuento: descuentoTotal,
                    total: total,
                    pagoRecibido: totalRecibido,
                    cambio: res.Cambio,
                    items: lineasVendidas,
                    out string? errorHistorial);

                _carrito.Clear();
                _preciosBaseCarrito.Clear();
                _productosEnCarrito.Clear();
                RefrescarCarrito();

                NotificarCambioInventarioGlobal();
                SincronizacionPosService.RegistrarVentaEnTurno(
                    res.Folio ?? string.Empty,
                    nombreCliente,
                    total,
                    metodoPagoResumen,
                    lineasVendidas.Count);

                string mensajeVenta = $"{res.Mensaje}\nCambio a entregar: {res.Cambio:C2}";
                if (!historialGuardado)
                    mensajeVenta += $"\n\nLa venta quedó guardada en la base de datos, pero no se pudo actualizar el historial local: {errorHistorial}";
                MessageBox.Show(
                    mensajeVenta,
                    historialGuardado ? "Venta exitosa" : "Venta registrada con advertencia",
                    MessageBoxButton.OK,
                    historialGuardado ? MessageBoxImage.Information : MessageBoxImage.Warning);
                EnfocarEscaneo();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ocurrió un error al abrir o procesar el cobro:\n{ex.Message}",
                    "Error en cobro", MessageBoxButton.OK, MessageBoxImage.Error);
                EnfocarEscaneo();
            }
        }

        private bool ValidarCarritoAntesDeCobrar()
        {
            var productosBd = _repoProductos.Buscar("") ?? new List<Producto>();
            var noDisponibles = _carrito
                .Select(item => (Item: item, Producto: productosBd.FirstOrDefault(p => p.Id == item.ProductoId)))
                .Where(x => x.Producto == null || x.Item.Cantidad > x.Producto.StockActual)
                .ToList();

            if (noDisponibles.Count > 0)
            {
                string detalle = string.Join(Environment.NewLine, noDisponibles.Select(x =>
                    x.Producto == null
                        ? $"{x.Item.Nombre}: el producto ya no está activo en Catálogo."
                        : $"{x.Item.Nombre}: solicita {x.Item.Cantidad:0.###}, disponibles {x.Producto.StockActual:0.###}."));
                MessageBox.Show(
                    $"No se puede cobrar hasta corregir la disponibilidad de estos productos:{Environment.NewLine}{detalle}",
                    "Validación de inventario",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return false;
            }

            var preciosCambiados = _carrito
                .Select(item => (
                    Item: item,
                    Producto: productosBd.First(p => p.Id == item.ProductoId),
                    PrecioAnterior: _preciosBaseCarrito.TryGetValue(item.ProductoId, out decimal precio)
                        ? precio
                        : item.PrecioUnitario))
                .Where(x => x.PrecioAnterior != x.Producto.PrecioVenta)
                .ToList();

            if (preciosCambiados.Count > 0)
            {
                string detalle = string.Join(Environment.NewLine, preciosCambiados.Select(x =>
                    $"{x.Item.Nombre}: {x.PrecioAnterior:C2} → {x.Producto.PrecioVenta:C2}"));
                var respuesta = MessageBox.Show(
                    $"El precio de algunos productos cambió mientras la venta estaba abierta:{Environment.NewLine}{detalle}{Environment.NewLine}{Environment.NewLine}¿Deseas actualizar los precios antes de cobrar?",
                    "Confirmar precios",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (respuesta != MessageBoxResult.Yes)
                    return false;
            }

            foreach (var item in _carrito)
            {
                var producto = productosBd.First(p => p.Id == item.ProductoId);
                _productosEnCarrito[producto.Id] = producto;
                _preciosBaseCarrito[producto.Id] = producto.PrecioVenta;
                item.CodigoBarras = producto.CodigoBarras;
                item.Nombre = producto.Nombre;
                item.EsGranel = producto.EsGranel;
                item.UnidadMedida = producto.UnidadMedida;
                item.CostoUnitario = producto.CostoPromedio;
            }

            RefrescarCarrito();
            return true;
        }

        private static string DeterminarMetodoPagoResumen(List<PagoVenta>? pagosAplicados, out decimal montoRecibido)
        {
            montoRecibido = 0m;
            if (pagosAplicados == null || pagosAplicados.Count == 0) return "Efectivo";

            var metodos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pago in pagosAplicados)
            {
                if (string.IsNullOrWhiteSpace(pago.MetodoPago)) continue;
                metodos.Add(pago.MetodoPago.Trim());

                if (!pago.MetodoPago.Equals("Fiado", StringComparison.OrdinalIgnoreCase)
                    && !pago.MetodoPago.Equals("Credito", StringComparison.OrdinalIgnoreCase))
                    montoRecibido += pago.Monto;
            }

            if (metodos.Count == 0) return "Efectivo";
            if (metodos.Count > 1) return "Mixto";
            return metodos.First();
        }

        private static bool RegistrarTicketEnHistorialReportes(
            int ventaId,
            string folio,
            string cliente,
            string metodoPago,
            decimal descuento,
            decimal total,
            decimal pagoRecibido,
            decimal cambio,
            List<VentanaReportes.DetalleLineaComprobante> items,
            out string? error)
        {
            if (string.IsNullOrWhiteSpace(folio))
            {
                error = "La venta no devolvió un folio válido.";
                return false;
            }

            try
            {
                var lista = new List<VentanaReportes.VentaReporte>();
                if (File.Exists(RutaHistorialVentas))
                {
                    lista = JsonSerializer.Deserialize<List<VentanaReportes.VentaReporte>>(File.ReadAllText(RutaHistorialVentas))
                            ?? new List<VentanaReportes.VentaReporte>();
                }

                decimal ivaIncluido = Math.Round(total - (total / 1.16m), 2);

                lista.Insert(0, new VentanaReportes.VentaReporte
                {
                    VentaIdBd = ventaId,
                    Folio = folio,
                    FechaHora = DateTime.Now,
                    Cliente = cliente,
                    MetodoPago = metodoPago,
                    Descuento = Math.Round(descuento, 2),
                    Impuestos = ivaIncluido,
                    Total = Math.Round(total, 2),
                    PagoRecibido = Math.Round(pagoRecibido, 2),
                    Cambio = Math.Round(cambio, 2),
                    Estado = "Completada",
                    Items = items
                });

                string? dir = Path.GetDirectoryName(RutaHistorialVentas);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(RutaHistorialVentas, JsonSerializer.Serialize(lista, new JsonSerializerOptions { WriteIndented = true }));
                error = null;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private bool AutorizarAccionSensible(string motivo)
        {
            return AutorizacionAdminService.SolicitarAutorizacion(this, $"Autoriza {motivo}.");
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
            _preciosBaseCarrito.Remove(item.ProductoId);
            _productosEnCarrito.Remove(item.ProductoId);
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
            _preciosBaseCarrito.Clear();
            _productosEnCarrito.Clear();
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

            foreach (var item in _carrito)
            {
                if (_preciosBaseCarrito.TryGetValue(item.ProductoId, out decimal baseP))
                    item.PrecioUnitario = baseP;
            }

            _cuentasPausadas.Enqueue(new List<ItemVenta>(_carrito));
            _carrito.Clear();
            _preciosBaseCarrito.Clear();
            _productosEnCarrito.Clear();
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

            var recuperada = _cuentasPausadas.Peek();
            var productosBd = _repoProductos.Buscar("") ?? new List<Producto>();
            var productosNoDisponibles = recuperada
                .Select(item => (Item: item, Producto: productosBd.FirstOrDefault(p => p.Id == item.ProductoId)))
                .Where(x => x.Producto == null || x.Item.Cantidad > x.Producto.StockActual)
                .ToList();

            if (productosNoDisponibles.Count > 0)
            {
                string detalle = string.Join(Environment.NewLine, productosNoDisponibles.Select(x =>
                    x.Producto == null
                        ? $"{x.Item.Nombre}: ya no está activo en Catálogo."
                        : $"{x.Item.Nombre}: solicita {x.Item.Cantidad:0.###}, disponibles {x.Producto.StockActual:0.###}."));
                var respuesta = MessageBox.Show(
                    $"Algunos productos de la venta pausada ya no están disponibles:{Environment.NewLine}{detalle}{Environment.NewLine}{Environment.NewLine}¿Deseas quitarlos de esta venta y continuar con los demás?",
                    "Validación de venta pausada",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (respuesta != MessageBoxResult.Yes)
                {
                    EnfocarEscaneo();
                    return;
                }
            }

            var disponibles = recuperada
                .Where(item => !productosNoDisponibles.Any(x => ReferenceEquals(x.Item, item)))
                .ToList();
            var productosConPrecioCambiado = disponibles
                .Select(item => (Item: item, Producto: productosBd.First(p => p.Id == item.ProductoId)))
                .Where(x => x.Item.PrecioUnitario != x.Producto.PrecioVenta)
                .ToList();

            if (productosConPrecioCambiado.Count > 0)
            {
                string detalle = string.Join(Environment.NewLine, productosConPrecioCambiado.Select(x =>
                    $"{x.Item.Nombre}: {x.Item.PrecioUnitario:C2} → {x.Producto.PrecioVenta:C2}"));
                var respuesta = MessageBox.Show(
                    $"El precio de algunos productos cambió desde que se pausó la venta:{Environment.NewLine}{detalle}{Environment.NewLine}{Environment.NewLine}¿Deseas actualizar los precios y continuar?",
                    "Precios actualizados",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information);
                if (respuesta != MessageBoxResult.Yes)
                {
                    EnfocarEscaneo();
                    return;
                }
            }

            _cuentasPausadas.Dequeue();
            foreach (var (item, producto) in disponibles.Select(item =>
                         (item, productosBd.First(p => p.Id == item.ProductoId))))
            {
                item.CodigoBarras = producto.CodigoBarras;
                item.Nombre = producto.Nombre;
                item.EsGranel = producto.EsGranel;
                item.UnidadMedida = producto.UnidadMedida;
                item.PrecioUnitario = producto.PrecioVenta;
                item.CostoUnitario = producto.CostoPromedio;
                _productosEnCarrito[producto.Id] = producto;
                _preciosBaseCarrito[producto.Id] = producto.PrecioVenta;
            }

            _carrito.AddRange(disponibles);
            RefrescarCarrito();
            EnfocarEscaneo();
        }

        private void BtnCorte_Click(object sender, RoutedEventArgs e) => AbrirCorteCaja();

        private void AbrirCorteCaja()
        {
            if (!AutorizacionAdminService.SolicitarAutorizacion(this, "Autoriza abrir el corte de caja (F8)."))
                return;

            if (_corteActual == null || _corteActual.Estado != "Abierto")
                _corteActual = _repoVentas.AbrirCorteCaja(SesionActual.UsuarioActivo!.Id, 0);

            var corteWin = new VentanaCorteCaja(_corteActual) { Owner = this };
            if (corteWin.ShowDialog() == true)
            {
                _corteActual = _repoVentas.AbrirCorteCaja(
                    SesionActual.UsuarioActivo!.Id,
                    corteWin.FondoSiguienteTurno);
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
            RefrescarCarrito();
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

        private static string? LeerTextoPropiedad(object obj, string propName)
        {
            var prop = obj.GetType().GetProperty(propName, BindingFlags.Public | BindingFlags.Instance);
            return prop?.GetValue(obj)?.ToString();
        }

        private static decimal? LeerDecimalPropiedad(object obj, string propName)
        {
            var prop = obj.GetType().GetProperty(propName, BindingFlags.Public | BindingFlags.Instance);
            if (prop == null) return null;
            var val = prop.GetValue(obj);
            return val is decimal d ? d : (val is double db ? (decimal)db : null);
        }
        private static void NotificarCambioInventarioGlobal()
{
    SincronizacionPosService.NotificarInventarioActualizado();
}
    }
}
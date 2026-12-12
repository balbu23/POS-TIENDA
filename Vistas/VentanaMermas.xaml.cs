using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using MiPOS.Datos;
using MiPOS.Modelos;
using MiPOS.Servicios;

namespace MiPOS.Vistas
{
    public partial class VentanaMermas : Window
    {
        private readonly RepositorioProductos _repoProductos = new();
        private readonly RepositorioMovimientosInventario _repoMovimientos = new();

        private readonly ObservableCollection<FolioMerma> _folios = new();
        private readonly ObservableCollection<LineaMerma> _itemsFolioActual = new();
        private readonly List<ProductoInventario> _catalogoProductos = new();
        private readonly List<ProveedorOpcion> _proveedoresDisponibles = new();

        private ProductoInventario? _productoSeleccionado;
        private FolioMerma? _folioEnEdicion;
        private FolioMerma? _folioEnProceso;
        private int _consecutivoFolio = 1;
        private bool _actualizandoSugerencias;
        private bool _panelInferiorVisible;
        private bool _mostrandoSoloProcesados;

        private static readonly string RutaProveedoresJson = Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "Data", "proveedores_pos.json");

        public VentanaMermas()
        {
            InitializeComponent();

            IcItemsFolio.ItemsSource = _itemsFolioActual;

            SincronizacionPosService.InventarioActualizado += OnInventarioActualizadoGlobal;
            SincronizacionPosService.ProveedoresActualizados += OnProveedoresActualizadosGlobal;
            Closed += (_, _) =>
            {
                SincronizacionPosService.InventarioActualizado -= OnInventarioActualizadoGlobal;
                SincronizacionPosService.ProveedoresActualizados -= OnProveedoresActualizadosGlobal;
            };

            CargarProveedoresDisponibles();
            CargarCatalogoYHistorialUnificado();

            DpFiltroDesde.SelectedDate = DateTime.Today.AddDays(-30);
            DpFiltroHasta.SelectedDate = DateTime.Today;

            ActualizarFolioHeaderYBoton();
            ActualizarTotalesFolioActual();
            AplicarFiltrosHistorial();
            ActualizarKpisSuperiores();
        }

        private void OnInventarioActualizadoGlobal() => Dispatcher.Invoke(() =>
        {
            CargarProveedoresDisponibles();
            RecargarProductosDesdeBd();
        });

        private void OnProveedoresActualizadosGlobal() => Dispatcher.Invoke(CargarProveedoresDisponibles);

        public void RecargarDesdeSincronizacion()
        {
            _folios.Clear();
            CargarProveedoresDisponibles();
            CargarCatalogoYHistorialUnificado();
            AplicarFiltrosHistorial();
            ActualizarKpisSuperiores();
        }

        // =========================================================================
        // NAVEGACIÓN ENTRE VISTAS: MERMAS ACTIVAS vs PROCESADOS
        // =========================================================================
        private void BtnVistaActivas_Click(object sender, RoutedEventArgs e)
        {
            _mostrandoSoloProcesados = false;
            BtnVistaActivas.Style = (Style)FindResource("BotonVistaProcesadosActivo");
            BtnVistaProcesados.Style = (Style)FindResource("BotonVistaProcesados");
            AplicarFiltrosHistorial();
        }

        private void BtnVistaProcesados_Click(object sender, RoutedEventArgs e)
        {
            _mostrandoSoloProcesados = true;
            BtnVistaProcesados.Style = (Style)FindResource("BotonVistaProcesadosActivo");
            BtnVistaActivas.Style = (Style)FindResource("BotonVistaProcesados");
            AplicarFiltrosHistorial();
        }

        // =========================================================================
        // ANIMACIÓN DEL PANEL INFERIOR (GRIS SUAVE #E5E8EC)
        // =========================================================================
        private void MostrarPanelFormulario()
        {
            if (_panelInferiorVisible) return;
            _panelInferiorVisible = true;

            PopupSugerenciasProd.IsOpen = false;
            PanelFormularioMerma.Visibility = Visibility.Visible;

            double alturaDestino = Math.Max(375, ActualHeight * 0.47);
            var animAltura = new DoubleAnimation(0, alturaDestino, TimeSpan.FromMilliseconds(240))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            PanelFormularioMerma.BeginAnimation(HeightProperty, animAltura);
        }

        private void OcultarPanelFormulario()
        {
            PopupSugerenciasProd.IsOpen = false;
            if (!_panelInferiorVisible)
            {
                PanelFormularioMerma.Visibility = Visibility.Collapsed;
                PanelFormularioMerma.Height = 0;
                return;
            }

            _panelInferiorVisible = false;
            var animAltura = new DoubleAnimation(PanelFormularioMerma.ActualHeight, 0, TimeSpan.FromMilliseconds(200))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };
            animAltura.Completed += (_, _) =>
            {
                if (!_panelInferiorVisible)
                    PanelFormularioMerma.Visibility = Visibility.Collapsed;
            };
            PanelFormularioMerma.BeginAnimation(HeightProperty, animAltura);
        }

        private void BtnMostrarPanelAgregar_Click(object sender, RoutedEventArgs e)
        {
            if (!AutorizacionAdminService.SolicitarAutorizacion(this, "Autoriza añadir un nuevo registro de merma."))
                return;

            LimpiarFormulario();
            CargarProveedoresDisponibles();
            RecargarProductosDesdeBd();
            MostrarPanelFormulario();
            TxtBuscarProducto.Focus();
        }

        private void BtnCerrarPanelFormulario_Click(object sender, RoutedEventArgs e)
        {
            LimpiarFormulario();
            OcultarPanelFormulario();
        }

        private void BtnLimpiarCampos_Click(object sender, RoutedEventArgs e)
        {
            var folioEditando = _folioEnEdicion;
            LimpiarFormulario();
            _folioEnEdicion = folioEditando;
            ActualizarFolioHeaderYBoton();
            TxtBuscarProducto.Focus();
        }

        // =========================================================================
        // CARGA DE PROVEEDORES (SINCRONIZADO Y FILTRANDO DADOS DE BAJA)
        // =========================================================================
        private void CargarProveedoresDisponibles()
        {
            _proveedoresDisponibles.Clear();
            _proveedoresDisponibles.Add(new ProveedorOpcion("Sin proveedor / Tienda", "Inventario interno"));

            var agregados = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "Sin proveedor / Tienda"
            };
            var dadosDeBaja = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Consultar servicio central de proveedores activos (excluyendo bajas)
            try
            {
                var activosServicio = SincronizacionPosService.ObtenerProveedoresActivos();
                foreach (var p in activosServicio)
                {
                    bool activo = LeerPropiedadBool(p, "Activo", true);
                    string nombre = LeerPropiedadTexto(p, "Empresa", "Nombre", "RazonSocial") ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(nombre)) continue;

                    if (!activo)
                    {
                        dadosDeBaja.Add(nombre);
                        continue;
                    }

                    if (agregados.Add(nombre))
                    {
                        string giro = LeerPropiedadTexto(p, "Giro", "Tipo", "Categoria") ?? "Proveedor General";
                        string tel = LeerPropiedadTexto(p, "Telefono", "Contacto") ?? string.Empty;
                        string sub = string.IsNullOrWhiteSpace(tel) ? giro : $"{giro} • {tel}";
                        _proveedoresDisponibles.Add(new ProveedorOpcion(nombre, sub));
                    }
                }
            }
            catch
            {
            }

            // 2. Complementar con proveedores_pos.json respetando estatus Activo / Baja
            try
            {
                if (File.Exists(RutaProveedoresJson))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(RutaProveedoresJson));
                    if (doc.RootElement.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in doc.RootElement.EnumerateArray())
                        {
                            string nombre = LeerJsonString(el, "Nombre", "Empresa", "RazonSocial");
                            if (string.IsNullOrWhiteSpace(nombre)) continue;

                            bool activo = LeerJsonBool(el, true, "Activo", "EsActivo");
                            string estatusTxt = LeerJsonString(el, "Estatus", "Estado");
                            if (!activo ||
                                estatusTxt.Equals("Baja", StringComparison.OrdinalIgnoreCase) ||
                                estatusTxt.Equals("Inactivo", StringComparison.OrdinalIgnoreCase))
                            {
                                dadosDeBaja.Add(nombre);
                                continue;
                            }

                            if (!dadosDeBaja.Contains(nombre) && agregados.Add(nombre))
                            {
                                string giro = LeerJsonString(el, "Giro", "Tipo", "Categoria");
                                string contacto = LeerJsonString(el, "Contacto", "Telefono");
                                string sub = !string.IsNullOrWhiteSpace(giro) ? giro : "Proveedor General";
                                if (!string.IsNullOrWhiteSpace(contacto)) sub += $" • {contacto}";
                                _proveedoresDisponibles.Add(new ProveedorOpcion(nombre, sub));
                            }
                        }
                    }
                }
            }
            catch
            {
            }

            // 3. Complementar con proveedores en productos activos (si no están dados de baja)
            try
            {
                var productosBd = _repoProductos.Buscar("") ?? new List<Producto>();
                foreach (var p in productosBd.Where(x => x.Activo))
                {
                    string? prov = LeerPropiedadTexto(p, "Proveedor", "ProveedorNombre", "Marca");
                    if (!string.IsNullOrWhiteSpace(prov) && !dadosDeBaja.Contains(prov) && agregados.Add(prov))
                    {
                        _proveedoresDisponibles.Add(new ProveedorOpcion(prov, "Proveedor General"));
                    }
                }
            }
            catch
            {
            }

            CboProveedorMerma.ItemsSource = null;
            CboProveedorMerma.ItemsSource = _proveedoresDisponibles;
            CboProveedorMerma.SelectedIndex = 0;

            if (CboFiltroProveedor != null)
            {
                var listaFiltro = new List<string> { "Todos los proveedores" };
                listaFiltro.AddRange(_proveedoresDisponibles.Select(p => p.Nombre));
                CboFiltroProveedor.ItemsSource = listaFiltro;
                if (CboFiltroProveedor.SelectedIndex < 0) CboFiltroProveedor.SelectedIndex = 0;
            }
        }

        private void RecargarProductosDesdeBd()
        {
            _catalogoProductos.Clear();
            var productosBd = _repoProductos.Buscar("") ?? new List<Producto>();

            foreach (var p in productosBd)
            {
                string prov = LeerPropiedadTexto(p, "Proveedor", "ProveedorNombre", "Marca") ?? "Sin proveedor / Tienda";
                _catalogoProductos.Add(new ProductoInventario(
                    productoId: p.Id,
                    sku: p.CodigoBarras,
                    codigoBarras: p.CodigoBarras,
                    nombre: p.Nombre,
                    stock: p.StockActual,
                    costoUnitario: p.CostoPromedio,
                    proveedor: prov,
                    esGranel: p.EsGranel,
                    entidad: p));
            }
        }

        private void CargarCatalogoYHistorialUnificado()
        {
            RecargarProductosDesdeBd();

            // Cargar historial persistido (Activas + Procesados)
            var guardados = MermasHistorialStorage.CargarTodos();
            var foliosCargados = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var f in guardados.OrderByDescending(x => x.Fecha))
            {
                _folios.Add(f);
                foliosCargados.Add(f.Folio);
            }

            // Sincronizar mermas congeladas desde SincronizacionPosService que aún no estén en el archivo
            var congeladas = SincronizacionPosService.ObtenerProductosCongeladosMerma();
            foreach (var grupo in congeladas.GroupBy(m => m.FolioMerma).OrderBy(g => g.Min(x => x.Fecha)))
            {
                if (foliosCargados.Contains(grupo.Key)) continue;

                var primero = grupo.First();
                var folioNuevo = new FolioMerma
                {
                    Folio = grupo.Key,
                    Fecha = primero.Fecha,
                    EstadoCatalogo = "Congelado por merma",
                    Items = grupo.Select(g =>
                    {
                        var prod = _catalogoProductos.FirstOrDefault(p => p.ProductoId == g.ProductoId);
                        return new LineaMerma
                        {
                            ProductoId = g.ProductoId,
                            Sku = g.Codigo,
                            NombreProducto = g.NombreProducto,
                            Cantidad = g.Cantidad,
                            CostoUnitario = g.CostoUnitario,
                            Motivo = g.Motivo,
                            Detalle = g.Estado,
                            Proveedor = prod?.Proveedor ?? "Sin proveedor / Tienda",
                            TipoProveedor = "Proveedor General",
                            EsGranel = prod?.EsGranel ?? false
                        };
                    }).ToList()
                };
                _folios.Insert(0, folioNuevo);
            }

            MermasHistorialStorage.GuardarTodos(_folios);
            _consecutivoFolio = _folios.Count + 1;
        }

        // =========================================================================
        // 1. BUSCADOR PREDICTIVO / ESCÁNER DE CÓDIGO DE BARRAS
        // =========================================================================
        private void TxtBuscarProducto_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!IsLoaded) return;
            string q = TxtBuscarProducto.Text.Trim();
            if (string.IsNullOrEmpty(q))
            {
                PopupSugerenciasProd.IsOpen = false;
                return;
            }

            var resultados = _catalogoProductos.Where(p =>
                p.Sku.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.CodigoBarras.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.Nombre.Contains(q, StringComparison.OrdinalIgnoreCase)
            ).Take(8).ToList();

            _actualizandoSugerencias = true;
            LstSugerenciasProd.ItemsSource = resultados;
            LstSugerenciasProd.SelectedIndex = -1;
            _actualizandoSugerencias = false;

            PopupSugerenciasProd.IsOpen = resultados.Count > 0;
        }

        private void TxtBuscarProducto_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                string texto = TxtBuscarProducto.Text.Trim();
                if (string.IsNullOrEmpty(texto)) return;

                var elegido = _catalogoProductos.FirstOrDefault(p =>
                                  string.Equals(p.CodigoBarras, texto, StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(p.Sku, texto, StringComparison.OrdinalIgnoreCase))
                              ?? (LstSugerenciasProd.Items.Count > 0 ? LstSugerenciasProd.Items[0] as ProductoInventario : null);

                if (elegido is not null)
                {
                    SeleccionarProducto(elegido);
                    PopupSugerenciasProd.IsOpen = false;
                    TxtCantidadMerma.Focus();
                    TxtCantidadMerma.SelectAll();
                }
            }
            else if (e.Key == Key.Escape)
            {
                PopupSugerenciasProd.IsOpen = false;
            }
        }

        private void LstSugerenciasProd_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_actualizandoSugerencias || LstSugerenciasProd.SelectedItem is not ProductoInventario prod) return;
            SeleccionarProducto(prod);
            PopupSugerenciasProd.IsOpen = false;
            TxtCantidadMerma.Focus();
            TxtCantidadMerma.SelectAll();
        }

        private void SeleccionarProducto(ProductoInventario prod)
        {
            _productoSeleccionado = prod;
            TxtBuscarProducto.Clear();

            decimal stockDisponibleReal = ObtenerStockDisponibleParaCaptura(prod);
            TxtNombreProdSeleccionado.Text = $"{prod.Nombre} (SKU: {prod.Sku})";
            TxtInfoStock.Text = prod.EsGranel ? $"{stockDisponibleReal:0.###} kg" : $"{stockDisponibleReal:0} pzas";
            TxtInfoCosto.Text = prod.CostoUnitario.ToString("C2");
            TxtInfoProveedor.Text = prod.Proveedor;

            var opcionProv = _proveedoresDisponibles.FirstOrDefault(x =>
                string.Equals(x.Nombre, prod.Proveedor, StringComparison.OrdinalIgnoreCase));
            if (opcionProv != null)
                CboProveedorMerma.SelectedItem = opcionProv;

            LblCantidadMerma.Text = prod.EsGranel ? "Peso (kg):" : "Cantidad (pzas):";
            TxtCantidadMerma.Text = prod.EsGranel ? "0.500" : "1";

            RecalcularImpactoYValidarStock();
        }

        private decimal ObtenerStockDisponibleParaCaptura(ProductoInventario prod)
        {
            decimal stockBase = prod.Stock;
            if (_folioEnEdicion is not null && !_folioEnEdicion.EsProcesado)
            {
                stockBase += _folioEnEdicion.Items.Where(i => i.ProductoId == prod.ProductoId).Sum(i => i.Cantidad);
            }
            decimal yaEnTicketActual = _itemsFolioActual.Where(i => i.ProductoId == prod.ProductoId).Sum(i => i.Cantidad);
            return Math.Max(0, stockBase - yaEnTicketActual);
        }

        // =========================================================================
        // 2. VALIDACIÓN DE CANTIDAD Y CÁLCULO DE IMPACTO
        // =========================================================================
        private void TxtCantidadMerma_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (IsLoaded) RecalcularImpactoYValidarStock();
        }

        private bool RecalcularImpactoYValidarStock()
        {
            TxtErrorStock.Visibility = Visibility.Collapsed;

            if (_productoSeleccionado is null)
            {
                TxtImpactoItem.Text = "$0.00";
                return false;
            }

            if (!TryParseDecimal(TxtCantidadMerma.Text, out decimal cantidad) || cantidad <= 0)
            {
                TxtImpactoItem.Text = "$0.00";
                TxtErrorStock.Text = "Ingresa una cantidad válida mayor a 0.";
                TxtErrorStock.Visibility = Visibility.Visible;
                return false;
            }

            if (!_productoSeleccionado.EsGranel && cantidad % 1 != 0)
            {
                TxtErrorStock.Text = "Este producto se vende por pieza entera (no admite decimales).";
                TxtErrorStock.Visibility = Visibility.Visible;
                TxtImpactoItem.Text = (cantidad * _productoSeleccionado.CostoUnitario).ToString("C2");
                return false;
            }

            decimal disponible = ObtenerStockDisponibleParaCaptura(_productoSeleccionado);
            decimal impacto = cantidad * _productoSeleccionado.CostoUnitario;
            TxtImpactoItem.Text = impacto.ToString("C2");

            if (cantidad > disponible)
            {
                string unidad = _productoSeleccionado.EsGranel ? "kg" : "pzas";
                TxtErrorStock.Text = $"La cantidad excede el stock disponible ({disponible:0.###} {unidad}).";
                TxtErrorStock.Visibility = Visibility.Visible;
                return false;
            }

            return true;
        }

        // =========================================================================
        // 3. PARTIDAS DEL FOLIO DE MERMA
        // =========================================================================
        private void BtnAgregarAlFolio_Click(object sender, RoutedEventArgs e)
        {
            if (_productoSeleccionado is null)
            {
                MessageBox.Show("Busca o escanea un producto antes de agregarlo al folio.",
                    "Producto requerido", MessageBoxButton.OK, MessageBoxImage.Information);
                TxtBuscarProducto.Focus();
                return;
            }

            if (!RecalcularImpactoYValidarStock())
            {
                MessageBox.Show(TxtErrorStock.Text, "Validación de cantidad", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtCantidadMerma.Focus();
                return;
            }

            TryParseDecimal(TxtCantidadMerma.Text, out decimal cantidad);
            string motivo = ObtenerTextoCombo(CboMotivoMerma);
            string detalle = TxtDetalleMerma.Text.Trim();
            var provSeleccionado = CboProveedorMerma.SelectedItem as ProveedorOpcion
                                   ?? new ProveedorOpcion("Sin proveedor / Tienda", "Inventario interno");

            var existente = _itemsFolioActual.FirstOrDefault(x =>
                x.ProductoId == _productoSeleccionado.ProductoId &&
                x.Motivo == motivo &&
                string.Equals(x.Proveedor, provSeleccionado.Nombre, StringComparison.OrdinalIgnoreCase));

            if (existente is not null)
            {
                existente.Cantidad += cantidad;
                if (!string.IsNullOrWhiteSpace(detalle))
                    existente.Detalle = string.IsNullOrWhiteSpace(existente.Detalle) ? detalle : $"{existente.Detalle}; {detalle}";
                IcItemsFolio.Items.Refresh();
            }
            else
            {
                _itemsFolioActual.Add(new LineaMerma
                {
                    ProductoId = _productoSeleccionado.ProductoId,
                    Sku = _productoSeleccionado.Sku,
                    NombreProducto = _productoSeleccionado.Nombre,
                    Cantidad = cantidad,
                    CostoUnitario = _productoSeleccionado.CostoUnitario,
                    Motivo = motivo,
                    Detalle = detalle,
                    Proveedor = provSeleccionado.Nombre,
                    TipoProveedor = provSeleccionado.TipoSubtitulo,
                    EsGranel = _productoSeleccionado.EsGranel
                });
            }

            decimal nuevoDisp = ObtenerStockDisponibleParaCaptura(_productoSeleccionado);
            TxtInfoStock.Text = _productoSeleccionado.EsGranel ? $"{nuevoDisp:0.###} kg" : $"{nuevoDisp:0} pzas";
            TxtDetalleMerma.Clear();
            TxtCantidadMerma.Text = _productoSeleccionado.EsGranel ? "0.500" : "1";

            ActualizarTotalesFolioActual();
            RecalcularImpactoYValidarStock();
            TxtBuscarProducto.Focus();
        }

        private void BtnQuitarItemFolio_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: LineaMerma linea }) return;
            _itemsFolioActual.Remove(linea);
            ActualizarTotalesFolioActual();

            if (_productoSeleccionado is not null && _productoSeleccionado.ProductoId == linea.ProductoId)
            {
                decimal disp = ObtenerStockDisponibleParaCaptura(_productoSeleccionado);
                TxtInfoStock.Text = _productoSeleccionado.EsGranel ? $"{disp:0.###} kg" : $"{disp:0} pzas";
                RecalcularImpactoYValidarStock();
            }
        }

        private void ActualizarTotalesFolioActual()
        {
            int count = _itemsFolioActual.Count;
            decimal total = _itemsFolioActual.Sum(i => i.Subtotal);

            TxtPlaceholderFolio.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
            TxtContadorItemsFolio.Text = $"3. Partidas en este folio ({count})";
            TxtTotalTicketFolio.Text = $"Total: {total:C2}";
        }

        // =========================================================================
        // 4. GUARDAR O EDITAR MERMA ACTIVA ("CONGELADO POR MERMA")
        // =========================================================================
        private void BtnGuardarFolio_Click(object sender, RoutedEventArgs e)
        {
            if (_itemsFolioActual.Count == 0 && _productoSeleccionado is not null && RecalcularImpactoYValidarStock())
            {
                BtnAgregarAlFolio_Click(sender, e);
            }

            if (_itemsFolioActual.Count == 0)
            {
                MessageBox.Show("Agrega al menos un producto al folio de merma antes de guardar.",
                    "Folio vacío", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtBuscarProducto.Focus();
                return;
            }

            int usuarioId = SesionActual.UsuarioActivo?.Id ?? 1;

            if (_folioEnEdicion is not null)
            {
                foreach (var itemAnt in _folioEnEdicion.Items)
                {
                    _ = _repoMovimientos.RegistrarIngresoMercancia(
                        productoId: itemAnt.ProductoId,
                        cantidad: itemAnt.Cantidad,
                        costoUnitario: itemAnt.CostoUnitario,
                        usuarioId: usuarioId,
                        referenciaDocumento: $"REV-MERMA-{_folioEnEdicion.Folio}-{Guid.NewGuid():N}".Substring(0, 24));
                }
                RecargarProductosDesdeBd();
            }

            foreach (var grupo in _itemsFolioActual.GroupBy(i => i.ProductoId))
            {
                var prod = _catalogoProductos.FirstOrDefault(p => p.ProductoId == grupo.Key);
                decimal requerido = grupo.Sum(x => x.Cantidad);
                if (prod is not null && requerido > prod.Stock)
                {
                    MessageBox.Show($"Stock insuficiente para '{prod.Nombre}'. Disponible: {prod.Stock:0.###}.",
                        "Stock insuficiente", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }

            foreach (var itemNuevo in _itemsFolioActual)
            {
                var prod = _catalogoProductos.FirstOrDefault(p => p.ProductoId == itemNuevo.ProductoId);
                if (prod is null) continue;

                string motivoCompleto = string.IsNullOrWhiteSpace(itemNuevo.Detalle)
                    ? itemNuevo.Motivo
                    : $"{itemNuevo.Motivo} ({itemNuevo.Detalle})";

                var resMerma = SincronizacionPosService.RegistrarMermaProducto(
                    producto: prod.Entidad,
                    cantidad: itemNuevo.Cantidad,
                    motivo: motivoCompleto,
                    usuarioId: usuarioId,
                    requiereReposicionProveedor: true);

                if (!resMerma.Exitoso)
                {
                    MessageBox.Show(resMerma.Mensaje, "Error al registrar merma", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }

            RecargarProductosDesdeBd();

            if (_folioEnEdicion is null)
            {
                string nuevoFolioId = $"MRM-{DateTime.Now:yyyyMMdd}-{_consecutivoFolio:D5}";
                var nuevoFolio = new FolioMerma
                {
                    Folio = nuevoFolioId,
                    Fecha = DateTime.Now,
                    EstadoCatalogo = "Congelado por merma",
                    Items = _itemsFolioActual.Select(ClonarLinea).ToList()
                };
                _consecutivoFolio++;
                _folios.Insert(0, nuevoFolio);
            }
            else
            {
                _folioEnEdicion.EstadoCatalogo = "Congelado por merma";
                _folioEnEdicion.Items = _itemsFolioActual.Select(ClonarLinea).ToList();
            }

            MermasHistorialStorage.GuardarTodos(_folios);
            SincronizacionPosService.NotificarInventarioActualizado();

            LimpiarFormulario();
            OcultarPanelFormulario();
            AplicarFiltrosHistorial();
            ActualizarKpisSuperiores();
        }

        private void LimpiarFormulario()
        {
            _folioEnEdicion = null;
            _productoSeleccionado = null;
            _itemsFolioActual.Clear();

            TxtBuscarProducto.Clear();
            TxtNombreProdSeleccionado.Text = "Sin producto seleccionado aún. Escanea o busca.";
            TxtInfoStock.Text = "—";
            TxtInfoCosto.Text = "$0.00";
            TxtInfoProveedor.Text = "—";
            LblCantidadMerma.Text = "Cantidad (pzas):";
            TxtCantidadMerma.Text = "1";
            TxtErrorStock.Visibility = Visibility.Collapsed;
            CboMotivoMerma.SelectedIndex = 0;
            if (CboProveedorMerma.Items.Count > 0) CboProveedorMerma.SelectedIndex = 0;
            TxtDetalleMerma.Clear();
            TxtImpactoItem.Text = "$0.00";

            ActualizarFolioHeaderYBoton();
            ActualizarTotalesFolioActual();
        }

        private void ActualizarFolioHeaderYBoton()
        {
            if (_folioEnEdicion is null)
            {
                string proximo = $"MRM-{DateTime.Now:yyyyMMdd}-{_consecutivoFolio:D5}";
                TxtTituloPanelInferior.Text = "Nueva merma";
                TxtBadgeFolioActual.Text = proximo;
                BtnGuardarFolio.Content = "Guardar folio de merma";
            }
            else
            {
                TxtTituloPanelInferior.Text = "Editar merma";
                TxtBadgeFolioActual.Text = _folioEnEdicion.Folio;
                BtnGuardarFolio.Content = $"Guardar cambios ({_folioEnEdicion.Folio})";
            }
        }

        // =========================================================================
        // 5. FLUJO PROFESIONAL DE PROCESAMIENTO DE MERMA, INVENTARIO Y TICKET
        // =========================================================================
        private void BtnProcesarFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: FolioMerma folio }) return;

            if (!AutorizacionAdminService.SolicitarAutorizacion(this,
                    $"Autoriza procesar y dictaminar el folio {folio.Folio} ({folio.ImpactoTotal:C2})."))
                return;

            _folioEnProceso = folio;
            TxtProcesarFolioTitulo.Text = folio.Folio;
            TxtProcesarResumenProducto.Text = $"{folio.ProductosCompleto}  •  Proveedor: {folio.ProveedorPrincipal}  •  Importe: {folio.ImpactoTotal:C2}";
            TxtFechaResolucion.Text = DateTime.Now.ToString("dd/MM/yyyy HH:mm");

            decimal totalPiezas = folio.Items.Sum(x => x.Cantidad);
            TxtPiezasRepuestas.Text = totalPiezas.ToString("0.###", CultureInfo.InvariantCulture);
            TxtFolioNotaProveedor.Clear();
            TxtAgenteProveedor.Clear();
            TxtObservacionesProceso.Clear();

            CboDictamenProceso.SelectedIndex = 0;
            ActualizarBannerDictamenProceso();
            ModalProcesarMerma.Visibility = Visibility.Visible;
        }

        private void CboDictamenProceso_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (IsLoaded) ActualizarBannerDictamenProceso();
        }

        private void ActualizarBannerDictamenProceso()
        {
            if (BannerImpactoProceso == null || TxtImpactoProcesoDetalle == null) return;
            int idx = CboDictamenProceso.SelectedIndex;

            if (idx == 0) // Cambio físico por proveedor
            {
                TxtPiezasRepuestas.IsEnabled = true;
                if (_folioEnProceso != null && (!TryParseDecimal(TxtPiezasRepuestas.Text, out decimal v) || v <= 0))
                    TxtPiezasRepuestas.Text = _folioEnProceso.Items.Sum(x => x.Cantidad).ToString("0.###", CultureInfo.InvariantCulture);

                BannerImpactoProceso.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#D6F2E1"));
                BannerImpactoProceso.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#9CD8B5"));
                TxtImpactoProcesoDetalle.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#166D3B"));
                TxtImpactoProcesoDetalle.Text = "Impacto: Sumará automáticamente las piezas repuestas al StockActual en SQLite y cambiará el estado a 'Procesado' (verde).";
            }
            else if (idx == 1) // Reembolso / Nota de crédito
            {
                TxtPiezasRepuestas.Text = "0";
                TxtPiezasRepuestas.IsEnabled = false;
                BannerImpactoProceso.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#D6F2E1"));
                BannerImpactoProceso.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#9CD8B5"));
                TxtImpactoProcesoDetalle.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#166D3B"));
                TxtImpactoProcesoDetalle.Text = "Impacto: Acredita el reembolso del proveedor sin sumar stock físico, libera la pérdida neta y cambia el estado a 'Procesado' (verde).";
            }
            else // Rechazada por proveedor o Pérdida definitiva
            {
                TxtPiezasRepuestas.Text = "0";
                TxtPiezasRepuestas.IsEnabled = false;
                BannerImpactoProceso.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FAD9D9"));
                BannerImpactoProceso.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E6A5A5"));
                TxtImpactoProcesoDetalle.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#A32B2B"));
                TxtImpactoProcesoDetalle.Text = "Impacto: Mantiene el descuento en inventario, consolida el importe en 'Pérdida Neta' (rojo) y cambia el estado a 'Pérdida' (rojo).";
            }
        }

        private void BtnCancelarModalProceso_Click(object sender, RoutedEventArgs e)
        {
            _folioEnProceso = null;
            ModalProcesarMerma.Visibility = Visibility.Collapsed;
        }

        private void BtnConfirmarProcesamiento_Click(object sender, RoutedEventArgs e)
        {
            if (_folioEnProceso is null) return;

            int idx = CboDictamenProceso.SelectedIndex;
            string dictamen = ObtenerTextoCombo(CboDictamenProceso);
            bool esRecuperado = idx == 0 || idx == 1; // Cambio físico o Reembolso => Procesado (verde)

            decimal piezasRepuestas = 0m;
            if (idx == 0)
            {
                if (!TryParseDecimal(TxtPiezasRepuestas.Text, out piezasRepuestas) || piezasRepuestas <= 0)
                {
                    MessageBox.Show("Ingresa la cantidad de piezas repuestas por el proveedor.",
                        "Validación de reposición", MessageBoxButton.OK, MessageBoxImage.Warning);
                    TxtPiezasRepuestas.Focus();
                    return;
                }
            }

            int usuarioId = SesionActual.UsuarioActivo?.Id ?? 1;

            // 1. Si es Cambio físico por proveedor, reintegrar piezas al StockActual en SQLite
            if (idx == 0 && piezasRepuestas > 0)
            {
                decimal totalOriginal = _folioEnProceso.Items.Sum(x => x.Cantidad);
                decimal restantePorAsignar = piezasRepuestas;

                for (int i = 0; i < _folioEnProceso.Items.Count; i++)
                {
                    var item = _folioEnProceso.Items[i];
                    decimal asignar = (i == _folioEnProceso.Items.Count - 1)
                        ? restantePorAsignar
                        : (totalOriginal > 0 ? Math.Round(piezasRepuestas * (item.Cantidad / totalOriginal), 3) : 0);

                    if (!item.EsGranel) asignar = Math.Round(asignar, 0);
                    if (asignar <= 0) continue;

                    restantePorAsignar = Math.Max(0, restantePorAsignar - asignar);

                    var resIngreso = _repoMovimientos.RegistrarIngresoMercancia(
                        productoId: item.ProductoId,
                        cantidad: asignar,
                        costoUnitario: item.CostoUnitario,
                        usuarioId: usuarioId,
                        referenciaDocumento: $"REP-MERMA-{_folioEnProceso.Folio}-{Guid.NewGuid():N}".Substring(0, 24),
                        proveedorNombre: item.Proveedor);

                    if (!resIngreso.Exitoso)
                    {
                        MessageBox.Show($"No se pudo reintegrar el stock de '{item.NombreProducto}': {resIngreso.Mensaje}",
                            "Error de inventario", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                }
            }

            // 2. Actualizar folio, dictamen, estado sincronizado ("Procesado" o "Pérdida") y archivar en Procesados
            _folioEnProceso.EsProcesado = true;
            _folioEnProceso.FechaProcesamiento = DateTime.Now;
            _folioEnProceso.DictamenProceso = dictamen;
            _folioEnProceso.EstadoCatalogo = esRecuperado ? "Procesado" : "Pérdida";
            _folioEnProceso.PiezasRepuestas = piezasRepuestas;
            _folioEnProceso.FolioNotaProveedor = TxtFolioNotaProveedor.Text.Trim();
            _folioEnProceso.AgenteProveedor = TxtAgenteProveedor.Text.Trim();
            _folioEnProceso.ObservacionesProceso = TxtObservacionesProceso.Text.Trim();

            var folioProcesado = _folioEnProceso;
            _folioEnProceso = null;
            ModalProcesarMerma.Visibility = Visibility.Collapsed;

            MermasHistorialStorage.GuardarTodos(_folios);
            RecargarProductosDesdeBd();
            SincronizacionPosService.NotificarInventarioActualizado();

            AplicarFiltrosHistorial();
            ActualizarKpisSuperiores();

            if (ChkImprimirAlConfirmar.IsChecked == true)
            {
                AbrirModalTicket(folioProcesado);
            }
        }

        // =========================================================================
        // LISTADO DE TARJETAS: FILTROS, KPI DINÁMICO Y ACCIONES ADMIN
        // =========================================================================
        private void FiltrosHistorial_Changed(object sender, TextChangedEventArgs e) => AplicarFiltrosHistorial();
        private void FiltrosHistorial_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (IsLoaded) AplicarFiltrosHistorial(); }
        private void FiltrosHistorial_DateChanged(object? sender, SelectionChangedEventArgs e) { if (IsLoaded) AplicarFiltrosHistorial(); }

        private void BtnFiltroHoy_Click(object sender, RoutedEventArgs e)
        {
            DpFiltroDesde.SelectedDate = DateTime.Today;
            DpFiltroHasta.SelectedDate = DateTime.Today;
        }

        private void BtnLimpiarFechas_Click(object sender, RoutedEventArgs e)
        {
            DpFiltroDesde.SelectedDate = null;
            DpFiltroHasta.SelectedDate = null;
        }

        private void AplicarFiltrosHistorial()
        {
            string q = TxtBuscarHistorial?.Text.Trim() ?? string.Empty;
            string estado = ObtenerTextoCombo(CboFiltroEstado);
            string motivo = ObtenerTextoCombo(CboFiltroMotivo);
            string proveedorFiltro = CboFiltroProveedor?.SelectedItem?.ToString() ?? "Todos los proveedores";
            DateTime? desde = DpFiltroDesde?.SelectedDate?.Date;
            DateTime? hasta = DpFiltroHasta?.SelectedDate?.Date;

            int activasCount = _folios.Count(f => !f.EsProcesado);
            int procesadosCount = _folios.Count(f => f.EsProcesado);
            BtnVistaActivas.Content = $"Mermas Activas ({activasCount})";
            BtnVistaProcesados.Content = $"Procesados ({procesadosCount})";

            var filtrados = _folios.Where(f =>
            {
                if (_mostrandoSoloProcesados && !f.EsProcesado) return false;
                if (!_mostrandoSoloProcesados && f.EsProcesado) return false;

                bool coincideTexto = string.IsNullOrEmpty(q) ||
                                     f.Folio.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                     f.MotivoODictamenCompleto.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                     f.ProveedorPrincipal.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                     f.FolioNotaProveedor.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                     f.Items.Any(i =>
                                         i.NombreProducto.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                         i.Sku.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                         i.Motivo.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                         i.Proveedor.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                         i.Detalle.Contains(q, StringComparison.OrdinalIgnoreCase));

                bool coincideEstado = estado == "Todos los resultados" ||
                                      string.Equals(f.EstadoCatalogo, estado, StringComparison.OrdinalIgnoreCase);

                bool coincideMotivo = motivo == "Todos los motivos" || f.Items.Any(i => i.Motivo == motivo);
                bool coincideProveedor = proveedorFiltro == "Todos los proveedores" ||
                                         f.Items.Any(i => string.Equals(i.Proveedor, proveedorFiltro, StringComparison.OrdinalIgnoreCase));

                DateTime fechaRef = f.EsProcesado && f.FechaProcesamiento.HasValue ? f.FechaProcesamiento.Value.Date : f.Fecha.Date;
                bool coincideDesde = !desde.HasValue || fechaRef >= desde.Value;
                bool coincideHasta = !hasta.HasValue || fechaRef <= hasta.Value;

                return coincideTexto && coincideEstado && coincideMotivo && coincideProveedor && coincideDesde && coincideHasta;
            }).ToList();

            ListaTarjetasMermas.ItemsSource = filtrados;
            TxtSinResultadosMermas.Visibility = filtrados.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            string etiquetaVista = _mostrandoSoloProcesados ? "procesados" : "activas";
            TxtContadorRegistros.Text = $"Mostrando: {filtrados.Count} registros ({etiquetaVista})";
            TxtTotalFiltrado.Text = $"Suma vista actual: {filtrados.Sum(x => x.ImpactoTotal):C2}";
        }

        private void ActualizarKpisSuperiores()
        {
            // Pérdida Neta = Mermas activas pendientes + Mermas procesadas con dictamen "Pérdida"
            decimal perdidaNeta = _folios
                .Where(f => !f.EsProcesado || f.EstadoCatalogo == "Pérdida")
                .Sum(f => f.ImpactoTotal);

            // Repuesto / Reembolsado = Mermas procesadas con dictamen "Procesado"
            decimal recuperadoProv = _folios
                .Where(f => f.EsProcesado && f.EstadoCatalogo == "Procesado")
                .Sum(f => f.ImpactoTotal);

            int activasCount = _folios.Count(f => !f.EsProcesado);
            int procesadosCount = _folios.Count(f => f.EsProcesado);

            TxtKpiPerdidaNeta.Text = perdidaNeta.ToString("C2");
            // Color rojo intenso (#A32B2B) siempre que exista pérdida (> $0.00), normal (#143628) cuando sea $0.00
            TxtKpiPerdidaNeta.Foreground = new SolidColorBrush(
                (Color)ColorConverter.ConvertFromString(perdidaNeta > 0m ? "#A32B2B" : "#143628"));

            TxtKpiRepuestoProveedor.Text = recuperadoProv.ToString("C2");
            TxtKpiProcesadosCount.Text = procesadosCount.ToString();
            TxtSubtituloPendienteProv.Text = activasCount == 1
                ? "1 merma activa pendiente de procesar"
                : $"{activasCount} mermas activas pendientes de procesar";
        }

        // =========================================================================
        // TICKET TÉRMICO FORMAL (VISTA PREVIA, IMPRESIÓN Y EXPORTAR A PDF)
        // =========================================================================
        private void BtnVerTicketFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: FolioMerma folio }) return;
            AbrirModalTicket(folio);
        }

        private void AbrirModalTicket(FolioMerma folio)
        {
            TxtTicketFolioHeader.Text = $"Folio: {folio.Folio}  •  {folio.EstadoCatalogo.ToUpperInvariant()}";
            TxtContenidoTicket.Text = MermasHistorialStorage.GenerarTextoTicketUnificado(folio);
            ModalTicket.Visibility = Visibility.Visible;
        }

        private void BtnImprimirTicket_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new PrintDialog();
            if (dlg.ShowDialog() == true)
            {
                var doc = new FlowDocument(new Paragraph(new Run(TxtContenidoTicket.Text)))
                {
                    PagePadding = new Thickness(30),
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 11
                };
                dlg.PrintDocument(((IDocumentPaginatorSource)doc).DocumentPaginator, TxtTicketFolioHeader.Text);
            }
        }

        private void BtnGuardarTicketPdf_Click(object sender, RoutedEventArgs e)
        {
            MermasHistorialStorage.ExportarTicketAPdf(TxtTicketFolioHeader.Text, TxtContenidoTicket.Text);
        }

        private void BtnCopiarTicket_Click(object sender, RoutedEventArgs e)
        {
            Clipboard.SetText(TxtContenidoTicket.Text);
            MessageBox.Show("Comprobante copiado al portapapeles.", "Ticket copiado", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void BtnCerrarModalTicket_Click(object sender, RoutedEventArgs e) => ModalTicket.Visibility = Visibility.Collapsed;

        private void BtnEditarFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: FolioMerma folio }) return;
            if (folio.EsProcesado) return;

            if (!AutorizacionAdminService.SolicitarAutorizacion(this,
                    $"Autoriza editar el folio de merma {folio.Folio} ({folio.ImpactoTotal:C2})."))
                return;

            CargarProveedoresDisponibles();
            _folioEnEdicion = folio;
            _productoSeleccionado = null;
            _itemsFolioActual.Clear();
            foreach (var item in folio.Items)
                _itemsFolioActual.Add(ClonarLinea(item));

            ActualizarFolioHeaderYBoton();
            ActualizarTotalesFolioActual();
            MostrarPanelFormulario();

            var primerItem = folio.Items.FirstOrDefault();
            if (primerItem is not null)
            {
                var prod = _catalogoProductos.FirstOrDefault(p => p.ProductoId == primerItem.ProductoId);
                if (prod is not null) SeleccionarProducto(prod);

                var optProv = _proveedoresDisponibles.FirstOrDefault(p =>
                    string.Equals(p.Nombre, primerItem.Proveedor, StringComparison.OrdinalIgnoreCase));
                if (optProv != null) CboProveedorMerma.SelectedItem = optProv;
            }
        }

        private void BtnEliminarFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: FolioMerma folio }) return;

            if (!AutorizacionAdminService.SolicitarAutorizacion(this,
                    $"Autoriza eliminar el folio de merma {folio.Folio} ({folio.ImpactoTotal:C2})."))
                return;

            int usuarioId = SesionActual.UsuarioActivo?.Id ?? 1;
            if (!folio.EsProcesado)
            {
                foreach (var item in folio.Items)
                {
                    _ = _repoMovimientos.RegistrarIngresoMercancia(
                        productoId: item.ProductoId,
                        cantidad: item.Cantidad,
                        costoUnitario: item.CostoUnitario,
                        usuarioId: usuarioId,
                        referenciaDocumento: $"DEL-MERMA-{folio.Folio}-{Guid.NewGuid():N}".Substring(0, 24));
                }
                RecargarProductosDesdeBd();
            }

            if (_folioEnEdicion == folio)
            {
                LimpiarFormulario();
                OcultarPanelFormulario();
            }

            _folios.Remove(folio);
            MermasHistorialStorage.GuardarTodos(_folios);
            SincronizacionPosService.NotificarInventarioActualizado();
            AplicarFiltrosHistorial();
            ActualizarKpisSuperiores();
        }

        private void BtnCerrar_Click(object sender, RoutedEventArgs e) => Close();

        // =========================================================================
        // UTILIDADES Y MODELOS DE DATOS
        // =========================================================================
        private static LineaMerma ClonarLinea(LineaMerma x) => new()
        {
            ProductoId = x.ProductoId,
            Sku = x.Sku,
            NombreProducto = x.NombreProducto,
            Cantidad = x.Cantidad,
            CostoUnitario = x.CostoUnitario,
            Motivo = x.Motivo,
            Detalle = x.Detalle,
            Proveedor = x.Proveedor,
            TipoProveedor = x.TipoProveedor,
            EsGranel = x.EsGranel
        };

        private static string ObtenerTextoCombo(ComboBox? combo) =>
            (combo?.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? string.Empty;

        private static bool TryParseDecimal(string? texto, out decimal valor) =>
            decimal.TryParse((texto ?? "").Replace(",", ".").Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out valor);

        private static string LeerJsonString(JsonElement el, params string[] propiedades)
        {
            foreach (var prop in propiedades)
            {
                if (el.TryGetProperty(prop, out var val) && val.ValueKind == JsonValueKind.String)
                {
                    string s = val.GetString() ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(s)) return s.Trim();
                }
            }
            return string.Empty;
        }

        private static bool LeerJsonBool(JsonElement el, bool defecto, params string[] propiedades)
        {
            foreach (var prop in propiedades)
            {
                if (el.TryGetProperty(prop, out var val))
                {
                    if (val.ValueKind == JsonValueKind.True) return true;
                    if (val.ValueKind == JsonValueKind.False) return false;
                }
            }
            return defecto;
        }

        private static string? LeerPropiedadTexto(object obj, params string[] nombres)
        {
            var tipo = obj.GetType();
            foreach (var nombre in nombres)
            {
                var prop = tipo.GetProperty(nombre, BindingFlags.Public | BindingFlags.Instance);
                string? val = prop?.GetValue(obj)?.ToString();
                if (!string.IsNullOrWhiteSpace(val)) return val.Trim();
            }
            return null;
        }

        private static bool LeerPropiedadBool(object obj, string nombre, bool defecto)
        {
            var prop = obj.GetType().GetProperty(nombre, BindingFlags.Public | BindingFlags.Instance);
            if (prop != null && prop.GetValue(obj) is bool b) return b;
            return defecto;
        }

        public sealed record ProveedorOpcion(string Nombre, string TipoSubtitulo)
        {
            public string DisplayCombo => $"{Nombre}  ({TipoSubtitulo})";
        }

        public sealed class ProductoInventario
        {
            public int ProductoId { get; set; }
            public string Sku { get; set; }
            public string CodigoBarras { get; set; }
            public string Nombre { get; set; }
            public decimal Stock { get; set; }
            public decimal CostoUnitario { get; set; }
            public string Proveedor { get; set; }
            public bool EsGranel { get; set; }
            public Producto Entidad { get; set; }

            public string SubtituloBusqueda =>
                $"SKU: {Sku} • Stock: {(EsGranel ? $"{Stock:0.###} kg" : $"{Stock:0} pzas")} • Costo: {CostoUnitario:C2}";

            public ProductoInventario(int productoId, string sku, string codigoBarras, string nombre, decimal stock, decimal costoUnitario, string proveedor, bool esGranel, Producto entidad)
            {
                ProductoId = productoId;
                Sku = sku;
                CodigoBarras = codigoBarras;
                Nombre = nombre;
                Stock = stock;
                CostoUnitario = costoUnitario;
                Proveedor = proveedor;
                EsGranel = esGranel;
                Entidad = entidad;
            }
        }

        public sealed class LineaMerma
        {
            public int ProductoId { get; set; }
            public string Sku { get; set; } = string.Empty;
            public string NombreProducto { get; set; } = string.Empty;
            public decimal Cantidad { get; set; }
            public decimal CostoUnitario { get; set; }
            public string Motivo { get; set; } = string.Empty;
            public string Detalle { get; set; } = string.Empty;
            public string Proveedor { get; set; } = "Sin proveedor / Tienda";
            public string TipoProveedor { get; set; } = "Proveedor General";
            public bool EsGranel { get; set; }

            public decimal Subtotal => Cantidad * CostoUnitario;
            public string SubtotalTexto => Subtotal.ToString("C2");
            public string SubtituloLinea =>
                $"{(EsGranel ? $"{Cantidad:0.###} kg" : $"{Cantidad:0} pza(s)")} × {CostoUnitario:C2} • {Proveedor} • {Motivo}" +
                (string.IsNullOrWhiteSpace(Detalle) ? "" : $" ({Detalle})");
        }

        public sealed class FolioMerma
        {
            public string Folio { get; set; } = string.Empty;
            public DateTime Fecha { get; set; }
            public bool EsProcesado { get; set; }
            public DateTime? FechaProcesamiento { get; set; }
            public string EstadoCatalogo { get; set; } = "Congelado por merma"; // "Congelado por merma" | "Procesado" | "Pérdida"
            public string DictamenProceso { get; set; } = string.Empty;
            public decimal PiezasRepuestas { get; set; }
            public string FolioNotaProveedor { get; set; } = string.Empty;
            public string AgenteProveedor { get; set; } = string.Empty;
            public string ObservacionesProceso { get; set; } = string.Empty;
            public List<LineaMerma> Items { get; set; } = new();

            public decimal ImpactoTotal => Items.Sum(i => i.Subtotal);
            public Visibility VisibilidadBotonProcesar => EsProcesado ? Visibility.Collapsed : Visibility.Visible;
            public Visibility VisibilidadBotonEditar => EsProcesado ? Visibility.Collapsed : Visibility.Visible;

            public string ProveedorPrincipal
            {
                get
                {
                    var provs = Items.Select(i => i.Proveedor).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct().ToList();
                    if (provs.Count == 0) return "Sin proveedor";
                    return provs.Count == 1 ? provs[0] : string.Join(", ", provs);
                }
            }

            public string TipoProveedorResumen
            {
                get
                {
                    var tipos = Items.Select(i => i.TipoProveedor).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct().ToList();
                    return tipos.Count > 0 ? tipos[0] : "Proveedor General";
                }
            }

            public string ProductosCompleto
            {
                get
                {
                    if (Items.Count == 0) return "Sin productos";
                    return string.Join(" • ", Items.Select(i => $"{i.NombreProducto} (SKU: {i.Sku})"));
                }
            }

            public string DetalleCompleto
            {
                get
                {
                    var partes = new List<string>();
                    var notas = Items.Where(i => !string.IsNullOrWhiteSpace(i.Detalle)).Select(i => i.Detalle).Distinct().ToList();
                    if (notas.Count > 0) partes.Add(string.Join(" | ", notas));
                    if (!string.IsNullOrWhiteSpace(FolioNotaProveedor)) partes.Add($"Nota Prov: {FolioNotaProveedor}");
                    if (!string.IsNullOrWhiteSpace(AgenteProveedor)) partes.Add($"Atendió: {AgenteProveedor}");
                    if (!string.IsNullOrWhiteSpace(ObservacionesProceso)) partes.Add($"Cierre: {ObservacionesProceso}");
                    return partes.Count > 0 ? string.Join(" • ", partes) : $"{Items.Count} partida(s) registrada(s)";
                }
            }

            public string MotivoODictamenCompleto
            {
                get
                {
                    var motivos = Items.Select(i => i.Motivo).Distinct().ToList();
                    string motivoTxt = motivos.Count > 0 ? string.Join(", ", motivos) : "—";
                    return EsProcesado && !string.IsNullOrWhiteSpace(DictamenProceso)
                        ? $"{motivoTxt} → {DictamenProceso}"
                        : motivoTxt;
                }
            }

            public string FechasResumen
            {
                get
                {
                    string reg = $"Reg: {Fecha:dd/MM/yyyy HH:mm}";
                    if (EsProcesado && FechaProcesamiento.HasValue)
                        return $"{reg}  |  Proc: {FechaProcesamiento.Value:dd/MM/yyyy HH:mm}";
                    return reg;
                }
            }

            public string CantidadTotalTexto
            {
                get
                {
                    string baseCant = Items.Count == 1
                        ? (Items[0].EsGranel ? $"{Items[0].Cantidad:0.###} kg" : $"{Items[0].Cantidad:0} pzas")
                        : $"{Items.Sum(i => i.Cantidad):0.###} uds";

                    if (EsProcesado && PiezasRepuestas > 0)
                        return $"{baseCant} (Repuestas: {PiezasRepuestas:0.###})";
                    return baseCant;
                }
            }
        }

        // =========================================================================
        // REPOSITORIO UNIFICADO COMPARTIDO ENTRE VENTANA MERMAS Y CATÁLOGO
        // =========================================================================
        public static class MermasHistorialStorage
        {
            private static readonly string RutaHistorialJson = Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory, "Data", "mermas_historial_completo.json");

            public static List<FolioMerma> CargarTodos()
            {
                try
                {
                    if (File.Exists(RutaHistorialJson))
                    {
                        var lista = JsonSerializer.Deserialize<List<FolioMerma>>(File.ReadAllText(RutaHistorialJson));
                        if (lista != null) return lista;
                    }
                }
                catch
                {
                }
                return new List<FolioMerma>();
            }

            public static void GuardarTodos(IEnumerable<FolioMerma> folios)
            {
                try
                {
                    string? dir = Path.GetDirectoryName(RutaHistorialJson);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    string json = JsonSerializer.Serialize(folios.ToList(), new JsonSerializerOptions { WriteIndented = true });
                    File.WriteAllText(RutaHistorialJson, json);
                }
                catch
                {
                }
            }

            public static FolioMerma? BuscarPorFolio(string folioMerma)
            {
                if (string.IsNullOrWhiteSpace(folioMerma)) return null;
                return CargarTodos().FirstOrDefault(f =>
                    string.Equals(f.Folio, folioMerma.Trim(), StringComparison.OrdinalIgnoreCase));
            }

            public static string GenerarTextoTicketUnificado(FolioMerma folio)
            {
                var sb = new StringBuilder();
                sb.AppendLine("==============================================");
                sb.AppendLine("       MiPOS - COMPROBANTE DE MERMA           ");
                sb.AppendLine("==============================================");
                sb.AppendLine($"Folio:        {folio.Folio}");
                sb.AppendLine($"Registro:     {folio.Fecha:dd/MM/yyyy HH:mm}");
                if (folio.EsProcesado && folio.FechaProcesamiento.HasValue)
                    sb.AppendLine($"Procesado:    {folio.FechaProcesamiento.Value:dd/MM/yyyy HH:mm}");
                sb.AppendLine($"Proveedor:    {folio.ProveedorPrincipal}");
                sb.AppendLine($"Estado:       {folio.EstadoCatalogo}");
                if (folio.EsProcesado && !string.IsNullOrWhiteSpace(folio.DictamenProceso))
                    sb.AppendLine($"Resolución:   {folio.DictamenProceso}");
                sb.AppendLine("----------------------------------------------");

                foreach (var item in folio.Items)
                {
                    string cant = item.EsGranel ? $"{item.Cantidad:0.###} kg" : $"{item.Cantidad:0} pza";
                    sb.AppendLine($"{item.NombreProducto}");
                    sb.AppendLine($"  SKU:        {item.Sku}");
                    sb.AppendLine($"  Cantidad:   {cant} x {item.CostoUnitario:C2} = {item.Subtotal:C2}");
                    sb.AppendLine($"  Proveedor:  {item.Proveedor}");
                    sb.AppendLine($"  Motivo:     {item.Motivo}");
                    if (!string.IsNullOrWhiteSpace(item.Detalle))
                        sb.AppendLine($"  Detalle:    {item.Detalle}");
                    sb.AppendLine();
                }

                sb.AppendLine("----------------------------------------------");
                sb.AppendLine($"ARTÍCULOS:        {folio.Items.Count}");
                sb.AppendLine($"IMPORTE MERMA:    {folio.ImpactoTotal:C2}");

                if (folio.EsProcesado)
                {
                    string movInv = folio.PiezasRepuestas > 0
                        ? $"+{folio.PiezasRepuestas:0.###} pzas reintegradas a SQLite"
                        : "Sin reintegro físico a inventario";
                    sb.AppendLine($"MOV. INVENTARIO:  {movInv}");
                    if (!string.IsNullOrWhiteSpace(folio.FolioNotaProveedor))
                        sb.AppendLine($"FOLIO PROVEEDOR:  {folio.FolioNotaProveedor}");
                    if (!string.IsNullOrWhiteSpace(folio.AgenteProveedor))
                        sb.AppendLine($"AGENTE/REPARTO:   {folio.AgenteProveedor}");
                    if (!string.IsNullOrWhiteSpace(folio.ObservacionesProceso))
                        sb.AppendLine($"OBSERVACIONES:    {folio.ObservacionesProceso}");
                }

                sb.AppendLine("==============================================");
                sb.AppendLine();
                sb.AppendLine("  ______________________    ______________________");
                sb.AppendLine("     Firma Administrador       Firma Proveedor/Rep.");
                sb.AppendLine("==============================================");
                return sb.ToString();
            }

            public static void ExportarTicketAPdf(string tituloFolio, string contenidoTicket)
            {
                var sfd = new SaveFileDialog
                {
                    Title = "Guardar Ticket de Merma en PDF",
                    Filter = "Documento PDF (*.pdf)|*.pdf",
                    FileName = $"{tituloFolio.Replace(":", "").Replace("•", "_").Replace(" ", "_")}_{DateTime.Now:yyyyMMdd_HHmm}.pdf"
                };

                if (sfd.ShowDialog() != true) return;

                try
                {
                    EscribirPdfSimpleMonoespaciado(sfd.FileName, contenidoTicket);
                    MessageBox.Show($"Ticket guardado en PDF correctamente:\n{sfd.FileName}",
                        "Exportación PDF exitosa", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"No se pudo guardar el PDF: {ex.Message}",
                        "Error al generar PDF", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }

            private static void EscribirPdfSimpleMonoespaciado(string rutaPdf, string texto)
            {
                var lineas = texto.Replace("\r\n", "\n").Split('\n');
                var sbStream = new StringBuilder();
                sbStream.AppendLine("BT");
                sbStream.AppendLine("/F1 9.5 Tf");
                sbStream.AppendLine("36 790 Td");
                sbStream.AppendLine("12 TL");

                foreach (var linea in lineas)
                {
                    string limpia = ConvertirAsciiSeguro(linea)
                        .Replace("\\", "\\\\")
                        .Replace("(", "\\(")
                        .Replace(")", "\\)");
                    sbStream.AppendLine($"({limpia}) Tj");
                    sbStream.AppendLine("T*");
                }
                sbStream.AppendLine("ET");

                string contenidoStream = sbStream.ToString();
                byte[] streamBytes = Encoding.ASCII.GetBytes(contenidoStream);

                var offsets = new List<int>();
                using var ms = new MemoryStream();
                void WriteAscii(string s)
                {
                    byte[] b = Encoding.ASCII.GetBytes(s);
                    ms.Write(b, 0, b.Length);
                }

                WriteAscii("%PDF-1.4\n");

                offsets.Add((int)ms.Position);
                WriteAscii("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");

                offsets.Add((int)ms.Position);
                WriteAscii("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");

                offsets.Add((int)ms.Position);
                WriteAscii("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>\nendobj\n");

                offsets.Add((int)ms.Position);
                WriteAscii($"4 0 obj\n<< /Length {streamBytes.Length} >>\nstream\n");
                ms.Write(streamBytes, 0, streamBytes.Length);
                WriteAscii("\nendstream\nendobj\n");

                offsets.Add((int)ms.Position);
                WriteAscii("5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Courier >>\nendobj\n");

                int xrefPos = (int)ms.Position;
                WriteAscii($"xref\n0 {offsets.Count + 1}\n");
                WriteAscii("0000000000 65535 f \n");
                foreach (int off in offsets)
                    WriteAscii($"{off:D10} 00000 n \n");

                WriteAscii($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF");
                File.WriteAllBytes(rutaPdf, ms.ToArray());
            }

            private static string ConvertirAsciiSeguro(string s)
            {
                string norm = s.Normalize(NormalizationForm.FormD);
                var sb = new StringBuilder();
                foreach (char c in norm)
                {
                    var cat = CharUnicodeInfo.GetUnicodeCategory(c);
                    if (cat != UnicodeCategory.NonSpacingMark)
                        sb.Append(c <= 126 ? c : '-');
                }
                return sb.ToString();
            }
        }
    }
}
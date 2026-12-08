using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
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

        private ProductoInventario? _productoSeleccionado;
        private FolioMerma? _folioEnEdicion;
        private FolioMerma? _folioPendienteEliminar;
        private int _consecutivoFolio = 1;
        private bool _actualizandoSugerencias;

        public VentanaMermas()
        {
            InitializeComponent();

            IcItemsFolio.ItemsSource = _itemsFolioActual;

            SincronizacionPosService.InventarioActualizado += OnInventarioActualizadoGlobal;
            Closed += (_, _) => SincronizacionPosService.InventarioActualizado -= OnInventarioActualizadoGlobal;

            CargarCatalogoYHistorialReal();

            DpFiltroDesde.SelectedDate = DateTime.Today.AddDays(-30);
            DpFiltroHasta.SelectedDate = DateTime.Today;

            ActualizarFolioHeaderYBoton();
            ActualizarTotalesFolioActual();
            AplicarFiltrosHistorial();
            ActualizarKpisSuperiores();
            OcultarPanelFormulario();
        }

        private void OnInventarioActualizadoGlobal() => Dispatcher.Invoke(RecargarProductosDesdeBd);

        // =========================================================================
        // CONTROL DE VISIBILIDAD DEL PANEL IZQUIERDO (AÑADIR / EDITAR)
        // =========================================================================
        private void MostrarPanelFormulario()
        {
            ColPanelFormulario.Width = new GridLength(465);
            ColSeparadorFormulario.Width = new GridLength(12);
            PanelFormularioMerma.Visibility = Visibility.Visible;
        }

        private void OcultarPanelFormulario()
        {
            PopupSugerenciasProd.IsOpen = false;
            PanelFormularioMerma.Visibility = Visibility.Collapsed;
            ColPanelFormulario.Width = new GridLength(0);
            ColSeparadorFormulario.Width = new GridLength(0);
        }

        private void BtnMostrarPanelAgregar_Click(object sender, RoutedEventArgs e)
        {
            if (_folioEnEdicion is not null)
                LimpiarFormulario();

            RecargarProductosDesdeBd();
            MostrarPanelFormulario();
            TxtBuscarProducto.Focus();
        }

        private void BtnCerrarPanelFormulario_Click(object sender, RoutedEventArgs e)
        {
            LimpiarFormulario();
            OcultarPanelFormulario();
        }

        private void RecargarProductosDesdeBd()
        {
            _catalogoProductos.Clear();
            var productosBd = _repoProductos.Buscar("") ?? new List<Producto>();

            foreach (var p in productosBd)
            {
                _catalogoProductos.Add(new ProductoInventario(
                    productoId: p.Id,
                    sku: p.CodigoBarras,
                    codigoBarras: p.CodigoBarras,
                    nombre: p.Nombre,
                    stock: p.StockActual,
                    costoUnitario: p.CostoPromedio,
                    proveedor: "Catálogo activo",
                    esGranel: p.EsGranel,
                    entidad: p));
            }
        }

        private void CargarCatalogoYHistorialReal()
        {
            RecargarProductosDesdeBd();

            // Reconstruir historial persistido desde SincronizacionPosService
            var congeladas = SincronizacionPosService.ObtenerProductosCongeladosMerma();
            foreach (var grupo in congeladas.GroupBy(m => m.FolioMerma).OrderBy(g => g.Min(x => x.Fecha)))
            {
                var primero = grupo.First();
                _folios.Insert(0, new FolioMerma
                {
                    Folio = grupo.Key,
                    Fecha = primero.Fecha,
                    Estado = "Activa (Pérdida)",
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
                            EsGranel = prod?.EsGranel ?? false
                        };
                    }).ToList()
                });
            }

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
            TxtNombreProdSeleccionado.Text = $"{prod.Nombre} ({prod.Sku})";
            TxtInfoStock.Text = prod.EsGranel ? $"{stockDisponibleReal:0.###} kg" : $"{stockDisponibleReal:0} pzas";
            TxtInfoCosto.Text = prod.CostoUnitario.ToString("C2");
            TxtInfoProveedor.Text = prod.Proveedor;

            LblCantidadMerma.Text = prod.EsGranel ? "Peso (kg):" : "Cantidad (pzas):";
            TxtCantidadMerma.Text = prod.EsGranel ? "0.500" : "1";

            RecalcularImpactoYValidarStock();
        }

        private decimal ObtenerStockDisponibleParaCaptura(ProductoInventario prod)
        {
            decimal stockBase = prod.Stock;
            if (_folioEnEdicion is not null && DescuentaStock(_folioEnEdicion.Estado))
            {
                stockBase += _folioEnEdicion.Items.Where(i => i.ProductoId == prod.ProductoId).Sum(i => i.Cantidad);
            }
            decimal yaEnTicketActual = _itemsFolioActual.Where(i => i.ProductoId == prod.ProductoId).Sum(i => i.Cantidad);
            return Math.Max(0, stockBase - yaEnTicketActual);
        }

        // =========================================================================
        // 2. VALIDACIÓN DE CANTIDAD / GRANEL Y CÁLCULO DE IMPACTO EN TIEMPO REAL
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

            string estadoSeleccionado = ObtenerTextoCombo(CboEstadoMerma);
            if (DescuentaStock(estadoSeleccionado) && cantidad > disponible)
            {
                string unidad = _productoSeleccionado.EsGranel ? "kg" : "pzas";
                TxtErrorStock.Text = $"La cantidad excede el stock disponible ({disponible:0.###} {unidad}).";
                TxtErrorStock.Visibility = Visibility.Visible;
                return false;
            }

            return true;
        }

        // =========================================================================
        // 3. LISTA MULTI-PRODUCTO (TICKET DE MERMA)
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

            var existente = _itemsFolioActual.FirstOrDefault(x => x.ProductoId == _productoSeleccionado.ProductoId && x.Motivo == motivo);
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
            TxtContadorItemsFolio.Text = $"Productos en este folio ({count})";
            TxtTotalTicketFolio.Text = $"Total folio: {total:C2}";
        }

        // =========================================================================
        // 4. RESOLUCIÓN / ESTADO Y GUARDAR / ACTUALIZAR FOLIO UNIFICADO
        // =========================================================================
        private void CboEstadoMerma_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded) return;
            string estado = ObtenerTextoCombo(CboEstadoMerma);
            TxtDescripcionEstado.Text = estado switch
            {
                "Activa (Pérdida)" => "Descuenta stock en SQLite, envía el artículo a Catálogo -> Mermas ('Congelado por Merma') y suma a 'Pérdida neta'.",
                "Pendiente reposición" => "Descuenta stock en SQLite, congela el artículo por merma y lo marca pendiente de reposición por proveedor.",
                "Repuesta por proveedor" => "Reingresa el stock al inventario y suma el monto a 'Repuesto por proveedor'.",
                "Cancelada" => "Revierte cualquier descuento de inventario y suma el monto a 'Mermas canceladas'.",
                _ => string.Empty
            };
            RecalcularImpactoYValidarStock();
        }

        private static bool DescuentaStock(string estado) =>
            estado == "Activa (Pérdida)" || estado == "Pendiente reposición";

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

            string nuevoEstado = ObtenerTextoCombo(CboEstadoMerma);
            int usuarioId = SesionActual.UsuarioActivo?.Id ?? 1;

            // Si estamos editando, revertir stock anterior en SQLite si aplicaba
            if (_folioEnEdicion is not null && DescuentaStock(_folioEnEdicion.Estado))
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

            // Validar stock final si el nuevo estado descuenta inventario
            if (DescuentaStock(nuevoEstado))
            {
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

                // Persistir cada partida en SQLite y enviar a Catálogo -> Mermas ("Congelado por Merma")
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
                        requiereReposicionProveedor: nuevoEstado == "Pendiente reposición");

                    if (!resMerma.Exitoso)
                    {
                        MessageBox.Show(resMerma.Mensaje, "Error al registrar merma", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                }
            }
            else if (_folioEnEdicion is not null && nuevoEstado == "Repuesta por proveedor" && !DescuentaStock(_folioEnEdicion.Estado))
            {
                foreach (var itemNuevo in _itemsFolioActual)
                {
                    _ = _repoMovimientos.RegistrarIngresoMercancia(
                        productoId: itemNuevo.ProductoId,
                        cantidad: itemNuevo.Cantidad,
                        costoUnitario: itemNuevo.CostoUnitario,
                        usuarioId: usuarioId,
                        referenciaDocumento: $"REP-PROV-{Guid.NewGuid():N}".Substring(0, 20));
                }
            }

            RecargarProductosDesdeBd();

            if (_folioEnEdicion is null)
            {
                var nuevoFolio = new FolioMerma
                {
                    Folio = $"MRM-{_consecutivoFolio:D4}",
                    Fecha = DateTime.Now,
                    Estado = nuevoEstado,
                    Items = _itemsFolioActual.Select(ClonarLinea).ToList()
                };
                _consecutivoFolio++;
                _folios.Insert(0, nuevoFolio);
            }
            else
            {
                _folioEnEdicion.Estado = nuevoEstado;
                _folioEnEdicion.Items = _itemsFolioActual.Select(ClonarLinea).ToList();
            }

            LimpiarFormulario();
            OcultarPanelFormulario();
            AplicarFiltrosHistorial();
            ActualizarKpisSuperiores();
        }

        private void BtnLimpiarCancelar_Click(object sender, RoutedEventArgs e)
        {
            bool estabaEditando = _folioEnEdicion is not null;
            LimpiarFormulario();
            if (estabaEditando)
                OcultarPanelFormulario();
        }

        private void LimpiarFormulario()
        {
            _folioEnEdicion = null;
            _productoSeleccionado = null;
            _itemsFolioActual.Clear();

            TxtBuscarProducto.Clear();
            TxtNombreProdSeleccionado.Text = "Ningún producto seleccionado";
            TxtInfoStock.Text = "—";
            TxtInfoCosto.Text = "$0.00";
            TxtInfoProveedor.Text = "—";
            LblCantidadMerma.Text = "Cantidad (pzas):";
            TxtCantidadMerma.Text = "1";
            TxtErrorStock.Visibility = Visibility.Collapsed;
            CboMotivoMerma.SelectedIndex = 0;
            TxtDetalleMerma.Clear();
            TxtImpactoItem.Text = "$0.00";
            CboEstadoMerma.SelectedIndex = 0;

            ActualizarFolioHeaderYBoton();
            ActualizarTotalesFolioActual();
        }

        private void ActualizarFolioHeaderYBoton()
        {
            if (_folioEnEdicion is null)
            {
                string proximo = $"MRM-{_consecutivoFolio:D4}";
                TxtTituloPanelIzquierdo.Text = "REGISTRAR MERMA";
                TxtBadgeFolioActual.Text = proximo;
                BtnGuardarFolio.Content = $"Guardar Folio {proximo}";
                BtnGuardarFolio.Tag = "NUEVO";
                BtnLimpiarCancelar.Content = "Limpiar";
            }
            else
            {
                TxtTituloPanelIzquierdo.Text = "EDITANDO FOLIO DE MERMA";
                TxtBadgeFolioActual.Text = _folioEnEdicion.Folio;
                BtnGuardarFolio.Content = $"Actualizar Folio {_folioEnEdicion.Folio}";
                BtnGuardarFolio.Tag = "EDICION";
                BtnLimpiarCancelar.Content = "Cancelar";
            }
        }

        // =========================================================================
        // PANEL DERECHO: FILTROS, ACCIONES POR FILA, TICKET Y ELIMINACIÓN ADMIN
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
            DateTime? desde = DpFiltroDesde?.SelectedDate?.Date;
            DateTime? hasta = DpFiltroHasta?.SelectedDate?.Date;

            var filtrados = _folios.Where(f =>
            {
                bool coincideTexto = string.IsNullOrEmpty(q) ||
                                     f.Folio.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                     f.MotivoPrincipal.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                     f.Items.Any(i =>
                                         i.NombreProducto.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                         i.Sku.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                         i.Motivo.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                         i.Detalle.Contains(q, StringComparison.OrdinalIgnoreCase));

                bool coincideEstado = estado == "Todos los estados" || f.Estado == estado;
                bool coincideMotivo = motivo == "Todos los motivos" || f.Items.Any(i => i.Motivo == motivo);
                bool coincideDesde = !desde.HasValue || f.Fecha.Date >= desde.Value;
                bool coincideHasta = !hasta.HasValue || f.Fecha.Date <= hasta.Value;

                return coincideTexto && coincideEstado && coincideMotivo && coincideDesde && coincideHasta;
            }).ToList();

            GridMermas.ItemsSource = filtrados;
            GridMermas.Items.Refresh();

            TxtContadorRegistros.Text = $"Registros: {filtrados.Count}";
            TxtTotalFiltrado.Text = $"Suma vista actual: {filtrados.Sum(x => x.ImpactoTotal):C2}";
        }

        private void ActualizarKpisSuperiores()
        {
            decimal perdidaNeta = _folios.Where(f => f.Estado == "Activa (Pérdida)").Sum(f => f.ImpactoTotal);
            decimal repuestoProv = _folios.Where(f => f.Estado == "Repuesta por proveedor").Sum(f => f.ImpactoTotal);
            decimal canceladas = _folios.Where(f => f.Estado == "Cancelada").Sum(f => f.ImpactoTotal);
            int pendientesCount = _folios.Count(f => f.Estado == "Pendiente reposición");

            TxtKpiPerdidaNeta.Text = perdidaNeta.ToString("C2");
            TxtKpiRepuestoProveedor.Text = repuestoProv.ToString("C2");
            TxtKpiMermasCanceladas.Text = canceladas.ToString("C2");
            TxtSubtituloPendienteProv.Text = pendientesCount == 1
                ? "1 folio pendiente de reposición"
                : $"{pendientesCount} folios pendientes de reposición";
        }

        private void BtnVerTicketFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: FolioMerma folio }) return;

            TxtTicketFolioHeader.Text = $"Folio: {folio.Folio}  •  {folio.Estado}";
            TxtContenidoTicket.Text = GenerarTextoTicket(folio);
            ModalTicket.Visibility = Visibility.Visible;
        }

        private static string GenerarTextoTicket(FolioMerma folio)
        {
            var sb = new StringBuilder();
            sb.AppendLine("==========================================");
            sb.AppendLine("           MiPOS - TICKET DE MERMA        ");
            sb.AppendLine("==========================================");
            sb.AppendLine($"Folio:   {folio.Folio}");
            sb.AppendLine($"Fecha:   {folio.Fecha:dd/MM/yyyy HH:mm}");
            sb.AppendLine($"Estado:  {folio.Estado}");
            sb.AppendLine("------------------------------------------");
            foreach (var item in folio.Items)
            {
                string cant = item.EsGranel ? $"{item.Cantidad:0.###} kg" : $"{item.Cantidad:0} pza";
                sb.AppendLine($"{item.NombreProducto} ({item.Sku})");
                sb.AppendLine($"  {cant} x {item.CostoUnitario:C2} = {item.Subtotal:C2}");
                sb.AppendLine($"  Motivo: {item.Motivo}");
                if (!string.IsNullOrWhiteSpace(item.Detalle))
                    sb.AppendLine($"  Nota:   {item.Detalle}");
                sb.AppendLine();
            }
            sb.AppendLine("------------------------------------------");
            sb.AppendLine($"ARTÍCULOS:     {folio.Items.Count}");
            sb.AppendLine($"IMPACTO TOTAL: {folio.ImpactoTotal:C2}");
            sb.AppendLine("==========================================");
            return sb.ToString();
        }

        private void BtnImprimirTicket_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new PrintDialog();
            if (dlg.ShowDialog() == true)
            {
                var doc = new FlowDocument(new Paragraph(new Run(TxtContenidoTicket.Text)))
                {
                    PagePadding = new Thickness(30),
                    FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                    FontSize = 11
                };
                dlg.PrintDocument(((IDocumentPaginatorSource)doc).DocumentPaginator, TxtTicketFolioHeader.Text);
            }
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

            _folioEnEdicion = folio;
            _productoSeleccionado = null;
            _itemsFolioActual.Clear();
            foreach (var item in folio.Items)
                _itemsFolioActual.Add(ClonarLinea(item));

            SeleccionarComboPorTexto(CboEstadoMerma, folio.Estado);
            ActualizarFolioHeaderYBoton();
            ActualizarTotalesFolioActual();
            MostrarPanelFormulario();

            var primerItem = folio.Items.FirstOrDefault();
            if (primerItem is not null)
            {
                var prod = _catalogoProductos.FirstOrDefault(p => p.ProductoId == primerItem.ProductoId);
                if (prod is not null) SeleccionarProducto(prod);
            }
        }

        private void BtnEliminarFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: FolioMerma folio }) return;

            if (!AutorizacionAdminService.SolicitarAutorizacion(this,
                    $"Autoriza eliminar el folio de merma {folio.Folio} ({folio.ImpactoTotal:C2}) y revertir su stock."))
                return;

            int usuarioId = SesionActual.UsuarioActivo?.Id ?? 1;
            if (DescuentaStock(folio.Estado))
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
            AplicarFiltrosHistorial();
            ActualizarKpisSuperiores();
        }

        private void PwdAdmin_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) BtnConfirmarEliminarAdmin_Click(sender, e);
        }

        private void BtnConfirmarEliminarAdmin_Click(object sender, RoutedEventArgs e)
        {
            _folioPendienteEliminar = null;
            ModalCredencialAdmin.Visibility = Visibility.Collapsed;
        }

        private void BtnCancelarAdmin_Click(object sender, RoutedEventArgs e)
        {
            _folioPendienteEliminar = null;
            ModalCredencialAdmin.Visibility = Visibility.Collapsed;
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
            EsGranel = x.EsGranel
        };

        private static string ObtenerTextoCombo(ComboBox? combo) =>
            (combo?.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? string.Empty;

        private static void SeleccionarComboPorTexto(ComboBox combo, string texto)
        {
            for (int i = 0; i < combo.Items.Count; i++)
            {
                if (combo.Items[i] is ComboBoxItem item &&
                    string.Equals(item.Content?.ToString(), texto, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedIndex = i;
                    return;
                }
            }
        }

        private static bool TryParseDecimal(string? texto, out decimal valor) =>
            decimal.TryParse((texto ?? "").Replace(",", ".").Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out valor);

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
            public bool EsGranel { get; set; }

            public decimal Subtotal => Cantidad * CostoUnitario;
            public string SubtotalTexto => Subtotal.ToString("C2");
            public string SubtituloLinea =>
                $"{(EsGranel ? $"{Cantidad:0.###} kg" : $"{Cantidad:0} pza(s)")} × {CostoUnitario:C2} • {Motivo}" +
                (string.IsNullOrWhiteSpace(Detalle) ? "" : $" ({Detalle})");
        }

        public sealed class FolioMerma
        {
            public string Folio { get; set; } = string.Empty;
            public DateTime Fecha { get; set; }
            public string Estado { get; set; } = "Activa (Pérdida)";
            public List<LineaMerma> Items { get; set; } = new();

            public decimal ImpactoTotal => Items.Sum(i => i.Subtotal);

            public string ProductosResumen
            {
                get
                {
                    if (Items.Count == 0) return "Sin productos";
                    if (Items.Count == 1) return Items[0].NombreProducto;
                    return $"{Items[0].NombreProducto} (+{Items.Count - 1} más)";
                }
            }

            public string DetalleResumen
            {
                get
                {
                    var notas = Items.Where(i => !string.IsNullOrWhiteSpace(i.Detalle)).Select(i => i.Detalle).Distinct().ToList();
                    return notas.Count > 0 ? string.Join(" | ", notas) : $"{Items.Count} línea(s) en folio";
                }
            }

            public string CantidadTotalTexto
            {
                get
                {
                    if (Items.Count == 1)
                        return Items[0].EsGranel ? $"{Items[0].Cantidad:0.###} kg" : $"{Items[0].Cantidad:0} pzas";
                    return $"{Items.Sum(i => i.Cantidad):0.###} uds";
                }
            }

            public string MotivoPrincipal
            {
                get
                {
                    var motivos = Items.Select(i => i.Motivo).Distinct().ToList();
                    if (motivos.Count == 0) return "—";
                    return motivos.Count == 1 ? motivos[0] : "Varios motivos";
                }
            }
        }
    }
}
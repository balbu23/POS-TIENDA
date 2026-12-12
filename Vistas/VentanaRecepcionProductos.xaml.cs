using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MiPOS.Datos;
using MiPOS.Modelos;
using MiPOS.Servicios;

namespace MiPOS.Vistas
{
    public partial class VentanaRecepcionProductos : Window
    {
        private readonly RepositorioProductos _repoProductos = new();
        private readonly RepositorioMovimientosInventario _repoMovimientos = new();

        private readonly ObservableCollection<RenglonTicketCompra> _ticketActual = new();
        private bool _registrandoCompra;
        private List<Producto> _catalogoProductos = new();
        private Producto? _productoEscaneadoCompra;
        private bool _actualizandoSugerencias;
        private bool _skuNuevoDuplicado;

        public VentanaRecepcionProductos()
        {
            InitializeComponent();

            GridTicketCompra.ItemsSource = _ticketActual;
            TxtFechaRecepcionHeader.Text = DateTime.Now.ToString("dd/MM/yyyy");

            SincronizacionPosService.ProveedoresActualizados += OnProveedoresActualizadosGlobal;
            SincronizacionPosService.InventarioActualizado += OnInventarioActualizadoGlobal;
            CatalogoEnvasesService.EnvasesActualizados += OnEnvasesActualizadosGlobal;

            Closed += (_, _) =>
            {
                SincronizacionPosService.ProveedoresActualizados -= OnProveedoresActualizadosGlobal;
                SincronizacionPosService.InventarioActualizado -= OnInventarioActualizadoGlobal;
                CatalogoEnvasesService.EnvasesActualizados -= OnEnvasesActualizadosGlobal;
            };

            CargarProveedores();
            CargarProductos();
            RecargarComboEnvasesNuevoProducto();
            RefrescarTicketsCompra();

            MostrarVista("Compra");
            TxtBuscarSkuCompra.Focus();
        }

        private void OnProveedoresActualizadosGlobal() => Dispatcher.Invoke(CargarProveedores);
        private void OnInventarioActualizadoGlobal() => Dispatcher.Invoke(() =>
        {
            CargarProductos();
            RefrescarTicketsCompra();
        });
        private void OnEnvasesActualizadosGlobal() => Dispatcher.Invoke(RecargarComboEnvasesNuevoProducto);

        // =========================================================================
        // NAVEGACIÓN ENTRE PESTAÑAS
        // =========================================================================
        private void BtnTabCompra_Click(object sender, RoutedEventArgs e)
        {
            MostrarVista("Compra");
            TxtBuscarSkuCompra.Focus();
        }

        private void BtnTabNuevoProducto_Click(object sender, RoutedEventArgs e)
        {
            MostrarVista("Nuevo");
            TxtNuevoSku.Focus();
        }

        private void BtnTabTicketsCompra_Click(object sender, RoutedEventArgs e)
        {
            RefrescarTicketsCompra();
            MostrarVista("Tickets");
            TxtBuscarTicketCompra.Focus();
        }

        private void MostrarVista(string vista)
        {
            PanelVistaCompra.Visibility = vista == "Compra" ? Visibility.Visible : Visibility.Collapsed;
            PanelVistaNuevoProducto.Visibility = vista == "Nuevo" ? Visibility.Visible : Visibility.Collapsed;
            PanelVistaTicketsCompra.Visibility = vista == "Tickets" ? Visibility.Visible : Visibility.Collapsed;

            BtnTabCompra.Style = (Style)FindResource(vista == "Compra" ? "BotonTabActivo" : "BotonTabInactivo");
            BtnTabNuevoProducto.Style = (Style)FindResource(vista == "Nuevo" ? "BotonTabActivo" : "BotonTabInactivo");
            BtnTabTicketsCompra.Style = (Style)FindResource(vista == "Tickets" ? "BotonTabActivo" : "BotonTabInactivo");
        }

        private void CargarProveedores()
        {
            var activos = SincronizacionPosService.ObtenerProveedoresActivos();

            var listaCompra = activos.Select(p => new OpcionProveedor
            {
                Id = p.Id,
                Nombre = p.Empresa
            }).ToList();

            if (listaCompra.Count == 0)
                listaCompra.Add(new OpcionProveedor { Id = 1, Nombre = "Proveedor General" });

            int? selCompra = CboProveedorCompra.SelectedValue as int?;
            CboProveedorCompra.ItemsSource = listaCompra;
            if (selCompra.HasValue && listaCompra.Any(x => x.Id == selCompra.Value))
                CboProveedorCompra.SelectedValue = selCompra.Value;
            else
                CboProveedorCompra.SelectedIndex = 0;

            var listaProducto = new List<OpcionProveedor>
            {
                new() { Id = 0, Nombre = "Sin proveedor" }
            };
            listaProducto.AddRange(listaCompra);

            CboProveedorProducto.ItemsSource = listaProducto;
            CboProveedorProducto.SelectedIndex = 0;
        }

        private void CargarProductos()
        {
            _catalogoProductos = _repoProductos.Buscar("")?.ToList() ?? new List<Producto>();
        }

        private void RecargarComboEnvasesNuevoProducto()
        {
            if (CboTipoEnvase == null) return;
            var activos = CatalogoEnvasesService.ObtenerActivos();
            CboTipoEnvase.ItemsSource = activos;
            if (activos.Count > 0)
            {
                CboTipoEnvase.SelectedIndex = 0;
                TxtImporteEnvase.Text = activos[0].PrecioDeposito.ToString("0.00", CultureInfo.InvariantCulture);
            }
        }

        private void CboTipoEnvase_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CboTipoEnvase?.SelectedItem is ItemEnvaseRetornable env)
                TxtImporteEnvase.Text = env.PrecioDeposito.ToString("0.00", CultureInfo.InvariantCulture);
        }

        private static bool LeerDecimal(string? texto, out decimal valor)
        {
            string limpio = (texto ?? string.Empty).Trim().Replace("$", "").Replace(',', '.');
            return decimal.TryParse(limpio, NumberStyles.Any, CultureInfo.InvariantCulture, out valor);
        }

        // =========================================================================
        // VISTA 1: REGISTRAR COMPRA (INGRESO DE INVENTARIO POR TICKET)
        // =========================================================================
        private void ChkConFolio_Changed(object sender, RoutedEventArgs e)
        {
            if (TxtFolioCompra == null) return;
            bool conFolio = ChkConFolio.IsChecked == true;
            TxtFolioCompra.IsEnabled = conFolio;
            TxtFolioCompra.Text = conFolio ? string.Empty : "SIN FOLIO";
            if (conFolio)
                TxtFolioCompra.Focus();
        }

        private void TxtBuscarSkuCompra_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!IsLoaded) return;
            string q = TxtBuscarSkuCompra.Text.Trim();
            if (string.IsNullOrEmpty(q))
            {
                PopupSugerenciasCompra.IsOpen = false;
                return;
            }

            var coincidencias = _catalogoProductos.Where(p =>
                (!string.IsNullOrEmpty(p.CodigoBarras) && p.CodigoBarras.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(p.Nombre) && p.Nombre.Contains(q, StringComparison.OrdinalIgnoreCase))
            ).Take(10).ToList();

            _actualizandoSugerencias = true;
            LstSugerenciasCompra.ItemsSource = coincidencias;
            LstSugerenciasCompra.SelectedIndex = -1;
            _actualizandoSugerencias = false;

            PopupSugerenciasCompra.IsOpen = coincidencias.Count > 0;
        }

        private void TxtBuscarSkuCompra_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                PopupSugerenciasCompra.IsOpen = false;
                BuscarProductoParaCompra();
            }
            else if (e.Key == Key.Escape)
            {
                PopupSugerenciasCompra.IsOpen = false;
            }
        }

        private void LstSugerenciasCompra_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_actualizandoSugerencias || LstSugerenciasCompra.SelectedItem is not Producto prod) return;
            PopupSugerenciasCompra.IsOpen = false;
            SeleccionarProductoCompra(prod);
        }

        private void BuscarProductoParaCompra()
        {
            string consulta = TxtBuscarSkuCompra.Text.Trim();
            if (string.IsNullOrWhiteSpace(consulta)) return;

            var prod = _catalogoProductos.FirstOrDefault(p =>
                           string.Equals(p.CodigoBarras, consulta, StringComparison.OrdinalIgnoreCase))
                       ?? _repoProductos.ObtenerPorCodigo(consulta)
                       ?? _catalogoProductos.FirstOrDefault(p =>
                           !string.IsNullOrEmpty(p.Nombre) && p.Nombre.Contains(consulta, StringComparison.OrdinalIgnoreCase));

            if (prod == null)
            {
                _productoEscaneadoCompra = null;
                TxtCompraNombreProd.Text = string.Empty;
                TxtCompraPrecioCompra.Text = "0.00";
                TxtCompraPrecioVenta.Text = "$0.00";
                MessageBox.Show($"No se encontró ningún producto activo con '{consulta}'.", "Compra", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtBuscarSkuCompra.SelectAll();
                return;
            }

            SeleccionarProductoCompra(prod);
        }

        private void SeleccionarProductoCompra(Producto prod)
        {
            _productoEscaneadoCompra = prod;
            TxtBuscarSkuCompra.Text = prod.CodigoBarras;
            TxtCompraNombreProd.Text = $"{prod.Nombre} ({prod.UnidadMedida})";
            TxtCompraPrecioCompra.Text = prod.CostoPromedio.ToString("0.00", CultureInfo.InvariantCulture);
            TxtCompraPrecioVenta.Text = prod.PrecioVenta.ToString("C2");
            ChkActualizarCostoBase.IsChecked = false;

            LblCompraCantidad.Text = prod.EsGranel ? $"Cantidad ({prod.UnidadMedida}):" : "Cantidad:";
            TxtCompraCantidad.Text = prod.EsGranel ? "1.000" : "1";
            TxtCompraCantidad.Focus();
            TxtCompraCantidad.SelectAll();
        }

        private void TxtCompraPrecioCompra_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                TxtCompraCantidad.Focus();
                TxtCompraCantidad.SelectAll();
            }
        }

        private void TxtCompraCantidad_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                BtnAgregarItemTicket_Click(sender, e);
            }
        }

        private void BtnAgregarItemTicket_Click(object sender, RoutedEventArgs e)
        {
            if (_productoEscaneadoCompra == null && !string.IsNullOrWhiteSpace(TxtBuscarSkuCompra.Text))
                BuscarProductoParaCompra();

            if (_productoEscaneadoCompra == null)
            {
                MessageBox.Show("Escanea o busca un producto válido primero.", "Ticket de compra", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtBuscarSkuCompra.Focus();
                return;
            }

            if (!LeerDecimal(TxtCompraPrecioCompra.Text, out decimal precioCompra) || precioCompra < 0)
            {
                MessageBox.Show("Ingresa un precio de compra válido.", "Ticket de compra", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtCompraPrecioCompra.Focus();
                TxtCompraPrecioCompra.SelectAll();
                return;
            }

            if (!LeerDecimal(TxtCompraCantidad.Text, out decimal cantidad) || cantidad <= 0)
            {
                MessageBox.Show("Ingresa una cantidad válida mayor a cero.", "Ticket de compra", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtCompraCantidad.Focus();
                TxtCompraCantidad.SelectAll();
                return;
            }

            if (!_productoEscaneadoCompra.EsGranel && cantidad % 1 != 0)
            {
                MessageBox.Show("Este producto se maneja por pieza entera (no admite decimales).", "Ticket de compra", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtCompraCantidad.Focus();
                TxtCompraCantidad.SelectAll();
                return;
            }

            bool actualizarCosto = ChkActualizarCostoBase.IsChecked == true;

            var existente = _ticketActual.FirstOrDefault(x => x.ProductoId == _productoEscaneadoCompra.Id);
            if (existente != null)
            {
                existente.Cantidad += cantidad;
                existente.PrecioCompra = precioCompra;
                existente.ActualizarCostoBase = existente.ActualizarCostoBase || actualizarCosto;
            }
            else
            {
                _ticketActual.Add(new RenglonTicketCompra(ActualizarTotalTicket)
                {
                    ProductoId = _productoEscaneadoCompra.Id,
                    Sku = _productoEscaneadoCompra.CodigoBarras,
                    Nombre = _productoEscaneadoCompra.Nombre,
                    Unidad = _productoEscaneadoCompra.UnidadMedida,
                    EsGranel = _productoEscaneadoCompra.EsGranel,
                    Cantidad = cantidad,
                    PrecioCompra = precioCompra,
                    PrecioVenta = _productoEscaneadoCompra.PrecioVenta,
                    ActualizarCostoBase = actualizarCosto
                });
            }

            ActualizarTotalTicket();

            _productoEscaneadoCompra = null;
            TxtBuscarSkuCompra.Clear();
            TxtCompraNombreProd.Clear();
            TxtCompraPrecioCompra.Text = "0.00";
            TxtCompraPrecioVenta.Text = "$0.00";
            ChkActualizarCostoBase.IsChecked = false;
            LblCompraCantidad.Text = "Cantidad:";
            TxtCompraCantidad.Text = "1";
            TxtBuscarSkuCompra.Focus();
        }

        private void TxtCantidadFila_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                TxtBuscarSkuCompra.Focus();
            }
        }

        private void TxtCantidadFila_LostFocus(object sender, RoutedEventArgs e)
        {
            if (sender is TextBox { DataContext: RenglonTicketCompra renglon })
            {
                renglon.NormalizarCantidad();
                ActualizarTotalTicket();
            }
        }

        private void BtnQuitarRenglonTicket_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: RenglonTicketCompra renglon })
            {
                _ticketActual.Remove(renglon);
                ActualizarTotalTicket();
                TxtBuscarSkuCompra.Focus();
            }
        }

        private void BtnLimpiarTicket_Click(object sender, RoutedEventArgs e)
        {
            if (_ticketActual.Count == 0) return;

            var resp = MessageBox.Show("¿Seguro que deseas vaciar todos los productos del ticket actual?",
                "Limpiar ticket", MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (resp != MessageBoxResult.Yes) return;

            _ticketActual.Clear();
            ActualizarTotalTicket();
            TxtBuscarSkuCompra.Focus();
        }

        private void ActualizarTotalTicket()
        {
            decimal total = _ticketActual.Sum(x => x.Importe);
            TxtTotalTicketCompra.Text = total.ToString("C2");
            TxtResumenRenglonesTicket.Text = _ticketActual.Count == 1
                ? "  •  1 artículo"
                : $"  •  {_ticketActual.Count} artículos";
        }

        private void BtnGenerarTicket_Click(object sender, RoutedEventArgs e)
        {
            if (_registrandoCompra) return;

            _registrandoCompra = true;
            if (sender is Button botonEnProceso) botonEnProceso.IsEnabled = false;
            try
            {
                RegistrarTicketCompra();
            }
            finally
            {
                _registrandoCompra = false;
                if (sender is Button botonRestaurar) botonRestaurar.IsEnabled = true;
            }
        }

        private void RegistrarTicketCompra()
        {
            if (_ticketActual.Count == 0)
            {
                MessageBox.Show("Agrega al menos un producto al ticket antes de generarlo.", "Ticket de compra", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (_ticketActual.Any(x => x.Cantidad <= 0))
            {
                MessageBox.Show("Verifica que todas las cantidades en el ticket sean mayores a cero.", "Ticket de compra", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            bool conFolio = ChkConFolio.IsChecked == true;
            string folio = conFolio ? TxtFolioCompra.Text.Trim() : $"COMP-{DateTime.Now:yyyyMMdd-HHmmss}";
            if (conFolio && string.IsNullOrWhiteSpace(folio))
            {
                MessageBox.Show("Ingresa el folio de la compra o desmarca 'Compra con folio / factura'.", "Ticket de compra", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtFolioCompra.Focus();
                return;
            }

            var provSel = CboProveedorCompra.SelectedItem as OpcionProveedor
                          ?? new OpcionProveedor { Id = 1, Nombre = "Proveedor General" };
            int usuarioId = SesionActual.UsuarioActivo?.Id ?? 1;

            var partidas = _ticketActual.Select(x => new ItemCompraRecepcion
            {
                ProductoId = x.ProductoId,
                Codigo = x.Sku,
                NombreProducto = x.Nombre,
                Cantidad = x.Cantidad,
                PrecioCompra = x.PrecioCompra
            }).ToList();

            var res = SincronizacionPosService.RegistrarTicketCompra(
                proveedorId: provSel.Id,
                proveedorNombre: provSel.Nombre,
                folioTicket: folio,
                partidas: partidas,
                usuarioId: usuarioId);

            if (!res.Exitoso)
            {
                MessageBox.Show(res.Mensaje, "Error al registrar compra", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // Si se pidió actualizar costo base explícitamente
            foreach (var item in _ticketActual.Where(x => x.ActualizarCostoBase))
            {
                var prodCat = _catalogoProductos.FirstOrDefault(p => p.Id == item.ProductoId);
                if (prodCat != null)
                {
                    prodCat.CostoPromedio = item.PrecioCompra;
                    _repoProductos.ActualizarProducto(prodCat);
                }
            }

            decimal totalTicket = _ticketActual.Sum(x => x.Importe);
            string resumenTicket =
                $"TICKET DE COMPRA REGISTRADO\n\n" +
                $"Folio: {folio}\n" +
                $"Proveedor: {provSel.Nombre}\n" +
                $"Fecha: {DateTime.Now:dd/MM/yyyy HH:mm}\n" +
                $"Artículos: {_ticketActual.Count}\n" +
                $"Total cargado a proveedor: {totalTicket:C2}";

            MessageBox.Show(resumenTicket, "Compra registrada", MessageBoxButton.OK, MessageBoxImage.Information);

            _ticketActual.Clear();
            ActualizarTotalTicket();
            CargarProductos();
            RefrescarTicketsCompra();
            TxtBuscarSkuCompra.Focus();
        }

        // =========================================================================
        // VISTA 2: REGISTRAR NUEVO PRODUCTO (SOLO ALTAS NUEVAS AL CATÁLOGO)
        // =========================================================================
        private void TxtNuevoSku_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!IsLoaded) return;
            ValidarSkuUnico();
        }

        private bool ValidarSkuUnico()
        {
            string sku = TxtNuevoSku.Text.Trim();
            if (string.IsNullOrEmpty(sku))
            {
                _skuNuevoDuplicado = false;
                BorderAlertaSkuDuplicado.Visibility = Visibility.Collapsed;
                BtnGuardarProducto.IsEnabled = true;
                return true;
            }

            bool existe = _catalogoProductos.Any(p =>
                              string.Equals(p.CodigoBarras, sku, StringComparison.OrdinalIgnoreCase))
                          || _repoProductos.ObtenerPorCodigo(sku) != null;

            _skuNuevoDuplicado = existe;
            BorderAlertaSkuDuplicado.Visibility = existe ? Visibility.Visible : Visibility.Collapsed;
            BtnGuardarProducto.IsEnabled = !existe;
            return !existe;
        }

        private void BtnIrARegistrarCompra_Click(object sender, RoutedEventArgs e)
        {
            string sku = TxtNuevoSku.Text.Trim();
            MostrarVista("Compra");
            if (!string.IsNullOrEmpty(sku))
            {
                TxtBuscarSkuCompra.Text = sku;
                BuscarProductoParaCompra();
            }
            else
            {
                TxtBuscarSkuCompra.Focus();
            }
        }

        private void ChkEsGranel_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            bool esGranel = ChkEsGranel.IsChecked == true;

            LblSku.Text = esGranel
                ? "SKU / Código de barras (opcional a granel):"
                : "SKU / Código de barras:";

            CboUnidadMedida.SelectedIndex = esGranel ? 1 : 0;

            BorderEnvaseRetornable.Visibility = esGranel ? Visibility.Collapsed : Visibility.Visible;
            if (esGranel)
                ChkLlevaEnvase.IsChecked = false;

            ActualizarEtiquetasPreciosGranel();
        }

        private void CboUnidadMedida_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (IsLoaded)
                ActualizarEtiquetasPreciosGranel();
        }

        private void ActualizarEtiquetasPreciosGranel()
        {
            bool esGranel = ChkEsGranel.IsChecked == true;
            if (!esGranel)
            {
                LblPrecioCompra.Text = "Precio de compra ($):";
                LblPrecioVenta.Text = "Precio de venta ($):";
                return;
            }

            string unidad = (CboUnidadMedida.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "KG";
            string sufijo = unidad.Equals("LT", StringComparison.OrdinalIgnoreCase) ? "Lt" : "Kg";
            LblPrecioCompra.Text = $"Precio de compra por {sufijo} ($):";
            LblPrecioVenta.Text = $"Precio de venta por {sufijo} ($):";
        }

        private void CalcularMargen_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (TxtMargenGanancia == null || TxtPrecioCompra == null || TxtPrecioVenta == null)
                return;

            if (!LeerDecimal(TxtPrecioCompra.Text, out decimal compra) ||
                !LeerDecimal(TxtPrecioVenta.Text, out decimal venta))
            {
                TxtMargenGanancia.Text = "$0.00 (0.00%)";
                return;
            }

            decimal gananciaPesos = venta - compra;
            decimal porcentaje = compra > 0 ? (gananciaPesos / compra) * 100m : 0m;
            TxtMargenGanancia.Text = $"{gananciaPesos:C2} ({porcentaje:0.00}%)";
        }

        private void ChkLlevaEnvase_Changed(object sender, RoutedEventArgs e)
        {
            if (PanelTipoEnvase == null) return;
            PanelTipoEnvase.Visibility = ChkLlevaEnvase.IsChecked == true
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void BtnGuardarProducto_Click(object sender, RoutedEventArgs e)
        {
            if (_skuNuevoDuplicado || !ValidarSkuUnico())
            {
                MessageBox.Show("Este SKU ya está registrado en el catálogo. Usa 'Registrar Compra' para ingresar stock o 'Catálogo' para editarlo.",
                    "SKU duplicado", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtNuevoSku.Focus();
                return;
            }

            bool esGranel = ChkEsGranel.IsChecked == true;
            string sku = TxtNuevoSku.Text.Trim();
            string nombre = TxtNuevoNombre.Text.Trim();

            if (string.IsNullOrWhiteSpace(nombre))
            {
                MessageBox.Show("Ingresa el nombre del producto.", "Nuevo producto", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtNuevoNombre.Focus();
                return;
            }

            if (!esGranel && string.IsNullOrWhiteSpace(sku))
            {
                MessageBox.Show("Ingresa o escanea el SKU / código de barras del producto.", "Nuevo producto", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtNuevoSku.Focus();
                return;
            }

            if (string.IsNullOrWhiteSpace(sku))
                sku = $"GRANEL-{DateTime.Now:HHmmss}";

            if (!LeerDecimal(TxtPrecioCompra.Text, out decimal precioCompra) || precioCompra < 0)
            {
                MessageBox.Show("Ingresa un precio de compra válido.", "Nuevo producto", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtPrecioCompra.Focus();
                return;
            }

            if (!LeerDecimal(TxtPrecioVenta.Text, out decimal precioVenta) || precioVenta < 0)
            {
                MessageBox.Show("Ingresa un precio de venta válido.", "Nuevo producto", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtPrecioVenta.Focus();
                return;
            }

            if (!LeerDecimal(TxtStockMinimo.Text, out decimal stockMinimo) || stockMinimo < 0)
                stockMinimo = 1;

            string unidad = (CboUnidadMedida.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? (esGranel ? "KG" : "PZA");
            DateTime? caducidad = DpCaducidad.SelectedDate;

            var nuevo = new Producto
            {
                CodigoBarras = sku,
                Nombre = nombre,
                EsGranel = esGranel,
                UnidadMedida = unidad,
                CostoPromedio = precioCompra,
                PrecioVenta = precioVenta,
                StockActual = 0,
                StockMinimo = stockMinimo,
                ControlaCaducidad = caducidad.HasValue
            };

            var res = _repoProductos.CrearProducto(nuevo);
            MessageBox.Show(res.Mensaje, "Registrar nuevo producto", MessageBoxButton.OK,
                res.Exitoso ? MessageBoxImage.Information : MessageBoxImage.Warning);

            if (res.Exitoso)
            {
                SincronizacionPosService.CambiarEstadoProducto(res.ProductoId, true);
                LimpiarFormularioNuevoProducto();
                CargarProductos();
                TxtNuevoSku.Focus();
            }
        }

        private void BtnLimpiarNuevoProducto_Click(object sender, RoutedEventArgs e)
        {
            LimpiarFormularioNuevoProducto();
            TxtNuevoSku.Focus();
        }

        private void LimpiarFormularioNuevoProducto()
        {
            _skuNuevoDuplicado = false;
            BorderAlertaSkuDuplicado.Visibility = Visibility.Collapsed;
            BtnGuardarProducto.IsEnabled = true;

            ChkEsGranel.IsChecked = false;
            TxtNuevoSku.Clear();
            CboUnidadMedida.SelectedIndex = 0;
            TxtNuevoNombre.Clear();
            CboCategoriaProducto.SelectedIndex = 0;
            CboProveedorProducto.SelectedIndex = 0;
            DpCaducidad.SelectedDate = null;
            TxtStockMinimo.Text = "1";

            TxtPrecioCompra.Text = "0.00";
            TxtPrecioVenta.Text = "0.00";
            TxtMargenGanancia.Text = "$0.00 (0.00%)";

            ChkLlevaEnvase.IsChecked = false;
            RecargarComboEnvasesNuevoProducto();
            ActualizarEtiquetasPreciosGranel();
        }

        // =========================================================================
        // VISTA 3: TICKETS DE COMPRA / CANCELACIÓN (ADMIN)
        // =========================================================================
        private void RefrescarTicketsCompra()
        {
            if (GridTicketsCompra == null) return;

            var activos = SincronizacionPosService.ObtenerTicketsCompraActivos();
            string q = (TxtBuscarTicketCompra?.Text ?? string.Empty).Trim();

            var filtrados = string.IsNullOrWhiteSpace(q)
                ? activos
                : activos.Where(t =>
                    t.Folio.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    t.ProveedorNombre.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    t.Partidas.Any(p => p.NombreProducto.Contains(q, StringComparison.OrdinalIgnoreCase))).ToList();

            GridTicketsCompra.ItemsSource = filtrados;
            if (filtrados.Count > 0)
            {
                GridTicketsCompra.SelectedIndex = 0;
            }
            else
            {
                GridDetalleTicketCompra.ItemsSource = null;
                TxtTituloDetalleTicketCompra.Text = "Detalle del Ticket Seleccionado";
                TxtSubtituloDetalleTicketCompra.Text = "No hay tickets de compra activos.";
            }
        }

        private void TxtBuscarTicketCompra_TextChanged(object sender, TextChangedEventArgs e) => RefrescarTicketsCompra();
        private void BtnRefrescarTicketsCompra_Click(object sender, RoutedEventArgs e) => RefrescarTicketsCompra();

        private void GridTicketsCompra_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (GridTicketsCompra.SelectedItem is not TicketCompraRegistro ticket)
                return;

            TxtTituloDetalleTicketCompra.Text = $"Ticket {ticket.Folio}  •  {ticket.Total:C2}";
            TxtSubtituloDetalleTicketCompra.Text = $"Proveedor: {ticket.ProveedorNombre}  •  Fecha: {ticket.Fecha:dd/MM/yyyy HH:mm}";
            GridDetalleTicketCompra.ItemsSource = ticket.Partidas;
        }

        private void BtnCancelarTicketCompraFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: TicketCompraRegistro ticket })
                return;

            if (!AutorizacionAdminService.SolicitarAutorizacion(this,
                    $"Autoriza cancelar el ticket de compra '{ticket.Folio}' ({ticket.Total:C2}) de {ticket.ProveedorNombre}."))
                return;

            string motivo = SolicitarMotivoCancelacionCompra(ticket.Folio);
            if (string.IsNullOrWhiteSpace(motivo))
                return;

            if (SincronizacionPosService.CancelarTicketCompra(ticket.Folio, motivo, out string mensaje))
            {
                MessageBox.Show(mensaje, "Ticket de compra cancelado", MessageBoxButton.OK, MessageBoxImage.Information);
                CargarProductos();
                RefrescarTicketsCompra();
            }
            else
            {
                MessageBox.Show(mensaje, "No se pudo cancelar", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private string SolicitarMotivoCancelacionCompra(string folio)
        {
            var dlg = new Window
            {
                Title = "Motivo de Cancelación de Compra",
                Width = 420,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FFFFFF")),
                FontFamily = FontFamily
            };

            var root = new StackPanel { Margin = new Thickness(20) };
            root.Children.Add(new TextBlock
            {
                Text = $"Cancelar Ticket {folio}",
                FontSize = 16,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#9E2F2F"))
            });
            root.Children.Add(new TextBlock
            {
                Text = "Se revertirá el stock ingresado y los artículos pasarán en rojo a Catálogo -> Cancelados. Indica el motivo:",
                FontSize = 12,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#071821")),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 12)
            });

            var txtMotivo = new TextBox
            {
                Height = 36,
                Padding = new Thickness(8, 4, 8, 4),
                FontSize = 13,
                Text = "Error de captura en recepción",
                Margin = new Thickness(0, 0, 0, 16)
            };
            root.Children.Add(txtMotivo);

            var botones = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnCancelar = new Button { Content = "Volver", Width = 95, Height = 34, Margin = new Thickness(0, 0, 8, 0), Cursor = Cursors.Hand };
            var btnOk = new Button
            {
                Content = "Confirmar Cancelación",
                Width = 160,
                Height = 34,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#B93838")),
                Cursor = Cursors.Hand
            };

            string resultado = string.Empty;
            btnCancelar.Click += (_, _) => dlg.DialogResult = false;
            btnOk.Click += (_, _) =>
            {
                if (string.IsNullOrWhiteSpace(txtMotivo.Text))
                {
                    MessageBox.Show("Escribe un motivo para la cancelación.", "Validación", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                resultado = txtMotivo.Text.Trim();
                dlg.DialogResult = true;
            };

            botones.Children.Add(btnCancelar);
            botones.Children.Add(btnOk);
            root.Children.Add(botones);
            dlg.Content = root;
            dlg.Loaded += (_, _) => { txtMotivo.Focus(); txtMotivo.SelectAll(); };

            return dlg.ShowDialog() == true ? resultado : string.Empty;
        }

        private void BtnCerrar_Click(object sender, RoutedEventArgs e) => Close();

        // =========================================================================
        // MODELOS AUXILIARES DE VISTA
        // =========================================================================
        private sealed class OpcionProveedor
        {
            public int Id { get; set; }
            public string Nombre { get; set; } = string.Empty;
        }

        public sealed class RenglonTicketCompra : INotifyPropertyChanged
        {
            private readonly Action? _onCantidadCambiada;
            private decimal _cantidad;
            private string _cantidadTexto = "1";
            private decimal _precioCompra;
            private bool _actualizarCostoBase;

            public RenglonTicketCompra(Action? onCantidadCambiada = null)
            {
                _onCantidadCambiada = onCantidadCambiada;
            }

            public int ProductoId { get; set; }
            public string Sku { get; set; } = string.Empty;
            public string Nombre { get; set; } = string.Empty;
            public string Unidad { get; set; } = "PZA";
            public bool EsGranel { get; set; }
            public decimal PrecioVenta { get; set; }

            public decimal Cantidad
            {
                get => _cantidad;
                set
                {
                    if (_cantidad == value) return;
                    _cantidad = value;
                    _cantidadTexto = EsGranel ? _cantidad.ToString("0.###", CultureInfo.InvariantCulture) : _cantidad.ToString("0", CultureInfo.InvariantCulture);
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(CantidadTexto));
                    OnPropertyChanged(nameof(Importe));
                }
            }

            public string CantidadTexto
            {
                get => _cantidadTexto;
                set
                {
                    _cantidadTexto = value;
                    OnPropertyChanged();

                    if (LeerDecimal(value, out decimal parsed) && parsed > 0)
                    {
                        _cantidad = EsGranel ? parsed : Math.Max(1, Math.Round(parsed, 0));
                        OnPropertyChanged(nameof(Cantidad));
                        OnPropertyChanged(nameof(Importe));
                        _onCantidadCambiada?.Invoke();
                    }
                }
            }

            public decimal PrecioCompra
            {
                get => _precioCompra;
                set
                {
                    _precioCompra = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(PrecioCompraTexto));
                    OnPropertyChanged(nameof(Importe));
                }
            }

            public bool ActualizarCostoBase
            {
                get => _actualizarCostoBase;
                set
                {
                    _actualizarCostoBase = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(PrecioCompraTexto));
                }
            }

            public string PrecioCompraTexto =>
                ActualizarCostoBase ? $"{PrecioCompra:C2} (Act.)" : PrecioCompra.ToString("C2");

            public decimal Importe => Cantidad * PrecioCompra;

            public void NormalizarCantidad()
            {
                if (!LeerDecimal(_cantidadTexto, out decimal parsed) || parsed <= 0)
                    parsed = 1;

                Cantidad = EsGranel ? parsed : Math.Max(1, Math.Round(parsed, 0));
            }

            public event PropertyChangedEventHandler? PropertyChanged;
            private void OnPropertyChanged([CallerMemberName] string? prop = null) =>
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
        }
    }
}
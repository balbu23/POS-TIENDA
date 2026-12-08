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
        private List<Producto> _catalogoProductos = new();
        private Producto? _productoEscaneadoCompra;
        private bool _actualizandoSugerencias;
        private bool _skuNuevoDuplicado;

        public VentanaRecepcionProductos()
        {
            InitializeComponent();

            GridTicketCompra.ItemsSource = _ticketActual;
            TxtFechaRecepcionHeader.Text = DateTime.Now.ToString("dd/MM/yyyy");

            CargarProveedores();
            CargarProductos();

            MostrarVistaCompra();
            TxtBuscarSkuCompra.Focus();
        }

        // =========================================================================
        // NAVEGACIÓN ENTRE PESTAÑAS (REGISTRAR COMPRA / REGISTRAR NUEVO PRODUCTO)
        // =========================================================================
        private void BtnTabCompra_Click(object sender, RoutedEventArgs e)
        {
            MostrarVistaCompra();
            TxtBuscarSkuCompra.Focus();
        }

        private void BtnTabNuevoProducto_Click(object sender, RoutedEventArgs e)
        {
            MostrarVistaNuevoProducto();
            TxtNuevoSku.Focus();
        }

        private void MostrarVistaCompra()
        {
            PanelVistaCompra.Visibility = Visibility.Visible;
            PanelVistaNuevoProducto.Visibility = Visibility.Collapsed;
            BtnTabCompra.Style = (Style)FindResource("BotonTabActivo");
            BtnTabNuevoProducto.Style = (Style)FindResource("BotonTabInactivo");
        }

        private void MostrarVistaNuevoProducto()
        {
            PanelVistaCompra.Visibility = Visibility.Collapsed;
            PanelVistaNuevoProducto.Visibility = Visibility.Visible;
            BtnTabCompra.Style = (Style)FindResource("BotonTabInactivo");
            BtnTabNuevoProducto.Style = (Style)FindResource("BotonTabActivo");
        }

        private void CargarProveedores()
        {
            var proveedores = new[]
            {
                new OpcionProveedor { Id = 0, Nombre = "Sin proveedor" },
                new OpcionProveedor { Id = 1, Nombre = "Proveedor General" }
            };

            CboProveedorProducto.ItemsSource = proveedores;
            CboProveedorProducto.SelectedIndex = 0;

            CboProveedorCompra.ItemsSource = proveedores.Where(p => p.Id != 0).ToList();
            if (CboProveedorCompra.Items.Count > 0)
                CboProveedorCompra.SelectedIndex = 0;
        }

        private void CargarProductos()
        {
            _catalogoProductos = _repoProductos.Buscar("")?.ToList() ?? new List<Producto>();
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

            // 1. Prioriza coincidencia exacta por código de barras / SKU (lector de barras)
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
                MessageBox.Show($"No se encontró ningún producto con '{consulta}'.", "Compra", MessageBoxButton.OK, MessageBoxImage.Warning);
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

            // Limpiar captura y devolver foco inmediato al SKU para escaneo continuo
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
            string folio = conFolio ? TxtFolioCompra.Text.Trim() : "SIN FOLIO";
            if (conFolio && string.IsNullOrWhiteSpace(folio))
            {
                MessageBox.Show("Ingresa el folio de la compra o desmarca 'Compra con folio / factura'.", "Ticket de compra", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtFolioCompra.Focus();
                return;
            }

            string proveedor = (CboProveedorCompra.SelectedItem as OpcionProveedor)?.Nombre ?? "Proveedor General";
            int usuarioId = SesionActual.UsuarioActivo?.Id ?? 1;

            foreach (var item in _ticketActual)
            {
                var resMov = _repoMovimientos.RegistrarIngresoMercancia(
                    productoId: item.ProductoId,
                    cantidad: item.Cantidad,
                    costoUnitario: item.PrecioCompra,
                    usuarioId: usuarioId,
                    referenciaDocumento: folio,
                    proveedorNombre: proveedor,
                    codigoLote: string.Empty,
                    fechaCaducidad: null);

                if (!resMov.Exitoso)
                {
                    MessageBox.Show($"Error al ingresar '{item.Nombre}': {resMov.Mensaje}", "Ticket de compra", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                if (item.ActualizarCostoBase)
                {
                    var prodCat = _catalogoProductos.FirstOrDefault(p => p.Id == item.ProductoId);
                    if (prodCat != null) prodCat.CostoPromedio = item.PrecioCompra;
                }
            }

            decimal totalTicket = _ticketActual.Sum(x => x.Importe);
            string resumenTicket =
                $"TICKET DE COMPRA GENERADO\n" +
                $"Folio: {folio}\n" +
                $"Proveedor: {proveedor}\n" +
                $"Fecha: {DateTime.Now:dd/MM/yyyy HH:mm}\n" +
                $"Artículos: {_ticketActual.Count}\n" +
                $"Total: {totalTicket:C2}";

            // Conectar aquí el guardado del encabezado del comprobante si tu módulo
            // de Reportes > Compras a Proveedores consulta una tabla dedicada de compras.
            _ = _repoMovimientos;

            MessageBox.Show(resumenTicket, "Ticket de compra", MessageBoxButton.OK, MessageBoxImage.Information);

            _ticketActual.Clear();
            ActualizarTotalTicket();
            CargarProductos();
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
            MostrarVistaCompra();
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

            CboUnidadMedida.SelectedIndex = esGranel ? 1 : 0; // KG o PZA

            // Ocultar opción de envase retornable si es producto a granel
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
            bool llevaEnvase = !esGranel && ChkLlevaEnvase.IsChecked == true;
            string? tipoEnvase = llevaEnvase
                ? (CboTipoEnvase.SelectedItem as ComboBoxItem)?.Content?.ToString()
                : null;
            _ = LeerDecimal(TxtImporteEnvase.Text, out decimal importeEnvase);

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
                _ = tipoEnvase;
                _ = importeEnvase;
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
            CboTipoEnvase.SelectedIndex = 0;
            TxtImporteEnvase.Text = "0.00";
            ActualizarEtiquetasPreciosGranel();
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
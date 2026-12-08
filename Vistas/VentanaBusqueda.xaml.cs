using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MiPOS.Datos;
using MiPOS.Modelos;
using MiPOS.Servicios;

namespace MiPOS.Vistas
{
    public partial class VentanaBusqueda : Window
    {
        private readonly RepositorioProductos _repoProductos = new();
        private List<ItemBusquedaProducto> _todosLosProductos = new();
        private string _categoriaFiltro = "TODOS";

        /// <summary>
        /// Producto elegido al cerrar con Enter / Seleccionar (o último agregado).
        /// </summary>
        public Producto? ProductoSeleccionado { get; private set; }

        /// <summary>
        /// Cantidad capturada en el control inferior (soporta decimales en productos a granel).
        /// </summary>
        public decimal CantidadSeleccionada { get; private set; } = 1m;

        /// <summary>
        /// Se dispara tanto al usar "Agregar y seguir (Ctrl + Enter)" como al confirmar selección.
        /// Útil para insertar renglones directo al ticket activo sin cerrar la ventana.
        /// </summary>
        public event Action<Producto, decimal>? ProductoAgregado;

        public VentanaBusqueda()
        {
            InitializeComponent();
            CargarCatalogoInicial();
            AplicarFiltros();
            Loaded += (_, _) => TxtBuscar.Focus();
        }

        private void CargarCatalogoInicial()
        {
            var lista = _repoProductos.Buscar("") ?? new List<Producto>();
            _todosLosProductos = lista
                .Select(p => new ItemBusquedaProducto(p))
                .Where(p => p.Activo) // Oculta por defecto los productos dados de baja / inactivos
                .ToList();
        }

        private void AplicarFiltros()
        {
            if (!IsLoaded || GridProductos == null) return;

            string q = (TxtBuscar?.Text ?? string.Empty).Trim().ToLowerInvariant();
            bool soloConStock = ChkSoloConStock?.IsChecked == true;

            var filtrados = _todosLosProductos.Where(p =>
            {
                bool coincideTexto = string.IsNullOrEmpty(q)
                    || (p.CodigoBarras?.ToLowerInvariant().Contains(q) ?? false)
                    || (p.Nombre?.ToLowerInvariant().Contains(q) ?? false)
                    || p.Categoria.ToLowerInvariant().Contains(q);

                bool coincideCategoria = _categoriaFiltro switch
                {
                    "TODOS" => true,
                    "GRANEL" => p.EsGranel,
                    _ => p.Categoria.Contains(_categoriaFiltro, StringComparison.OrdinalIgnoreCase)
                };

                bool cumpleStock = !soloConStock || p.StockActual > 0;

                return coincideTexto && coincideCategoria && cumpleStock;
            }).ToList();

            GridProductos.ItemsSource = filtrados;
            TxtContadorResultados.Text = filtrados.Count == 1
                ? "1 producto encontrado"
                : $"{filtrados.Count} productos encontrados";

            if (filtrados.Count > 0)
            {
                GridProductos.SelectedIndex = 0;
                GridProductos.ScrollIntoView(filtrados[0]);
            }
        }

        // =========================================================================
        // EVENTOS DE BÚSQUEDA Y FILTROS
        // =========================================================================
        private void TxtBuscar_TextChanged(object sender, TextChangedEventArgs e)
        {
            OcultarAviso();
            AplicarFiltros();
        }

        private void ChipCategoria_Checked(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton rb && rb.Tag is string tag)
            {
                _categoriaFiltro = tag;
                AplicarFiltros();
                TxtBuscar?.Focus();
            }
        }

        private void FiltroStock_Changed(object sender, RoutedEventArgs e)
        {
            AplicarFiltros();
            TxtBuscar?.Focus();
        }

        private void GridProductos_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (GridProductos.SelectedItem is ItemBusquedaProducto item)
            {
                TxtUnidadCantidad.Text = item.UnidadMedida;
                TxtCantidad.Text = "1";
            }
        }

        // =========================================================================
        // NAVEGACIÓN FLUIDA CON TECLADO (CERO RATÓN)
        // =========================================================================
        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                BtnCancelar_Click(sender, e);
            }
            else if (e.Key == Key.F4)
            {
                e.Handled = true;
                TxtCantidad.Focus();
                TxtCantidad.SelectAll();
            }
            else if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                e.Handled = true;
                AgregarYSeguir();
            }
        }

        private void TxtBuscar_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Down)
            {
                MoverSeleccionTabla(1);
                e.Handled = true;
            }
            else if (e.Key == Key.Up)
            {
                MoverSeleccionTabla(-1);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
                    AgregarYSeguir();
                else
                    ConfirmarSeleccion();
            }
        }

        private void GridProductos_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
                    AgregarYSeguir();
                else
                    ConfirmarSeleccion();
            }
        }

        private void TxtCantidad_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
                    AgregarYSeguir();
                else
                    ConfirmarSeleccion();
            }
        }

        private void MoverSeleccionTabla(int delta)
        {
            int total = GridProductos.Items.Count;
            if (total == 0) return;

            int actual = GridProductos.SelectedIndex;
            int nuevo = actual < 0 ? 0 : Math.Clamp(actual + delta, 0, total - 1);

            GridProductos.SelectedIndex = nuevo;
            GridProductos.ScrollIntoView(GridProductos.SelectedItem);
            // El foco permanece intacto en TxtBuscar para seguir escribiendo sin interrupción
        }

        private void GridProductos_MouseDoubleClick(object sender, MouseButtonEventArgs e) => ConfirmarSeleccion();
        private void BtnSeleccionar_Click(object sender, RoutedEventArgs e) => ConfirmarSeleccion();
        private void BtnAgregarYSeguir_Click(object sender, RoutedEventArgs e) => AgregarYSeguir();

        private void BtnCancelar_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        // =========================================================================
        // VALIDACIÓN Y CONFIRMACIÓN (ENTER / CTRL + ENTER)
        // =========================================================================
        private bool IntentarObtenerSeleccionValida(out ItemBusquedaProducto item, out decimal cantidad)
        {
            item = null!;
            cantidad = 1m;

            if (GridProductos.SelectedItem is not ItemBusquedaProducto seleccionado)
            {
                MostrarAviso("Selecciona un producto de la lista.", esError: true);
                TxtBuscar.Focus();
                return false;
            }

            if (seleccionado.SinStock)
            {
                MostrarAviso($"Sin existencia disponible: '{seleccionado.Nombre}' tiene Stock = 0.", esError: true);
                TxtBuscar.Focus();
                TxtBuscar.SelectAll();
                return false;
            }

            string limpio = (TxtCantidad.Text ?? string.Empty).Trim().Replace(',', '.');
            if (!decimal.TryParse(limpio, NumberStyles.Any, CultureInfo.InvariantCulture, out cantidad) || cantidad <= 0)
            {
                MostrarAviso("Ingresa una cantidad válida mayor a cero.", esError: true);
                TxtCantidad.Focus();
                TxtCantidad.SelectAll();
                return false;
            }

            if (!seleccionado.EsGranel && cantidad % 1 != 0)
            {
                MostrarAviso($"'{seleccionado.Nombre}' se vende por unidad entera ({seleccionado.UnidadMedida}).", esError: true);
                TxtCantidad.Focus();
                TxtCantidad.SelectAll();
                return false;
            }

            item = seleccionado;
            return true;
        }

        private void AgregarYSeguir()
        {
            if (!IntentarObtenerSeleccionValida(out var item, out decimal cantidad))
                return;

            ProductoSeleccionado = item.Entidad;
            CantidadSeleccionada = cantidad;
            ProductoAgregado?.Invoke(item.Entidad, cantidad);

            string cantTexto = item.EsGranel
                ? cantidad.ToString("0.###", CultureInfo.InvariantCulture)
                : cantidad.ToString("0", CultureInfo.InvariantCulture);

            MostrarAviso($"✓ Agregado al ticket: {cantTexto} {item.UnidadMedida} de {item.Nombre}", esError: false);

            TxtCantidad.Text = "1";
            TxtBuscar.Focus();
            TxtBuscar.SelectAll();
        }

        private void ConfirmarSeleccion()
        {
            if (!IntentarObtenerSeleccionValida(out var item, out decimal cantidad))
                return;

            ProductoSeleccionado = item.Entidad;
            CantidadSeleccionada = cantidad;
            ProductoAgregado?.Invoke(item.Entidad, cantidad);

            DialogResult = true;
            Close();
        }

        private void MostrarAviso(string mensaje, bool esError)
        {
            TxtAviso.Text = mensaje;
            if (esError)
            {
                BorderAviso.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FAD9D9"));
                BorderAviso.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#D98B8B"));
                TxtAviso.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#9E2F2F"));
            }
            else
            {
                BorderAviso.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#D6F2E1"));
                BorderAviso.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#8FD1AA"));
                TxtAviso.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#156938"));
            }
            BorderAviso.Visibility = Visibility.Visible;
        }

        private void OcultarAviso() => BorderAviso.Visibility = Visibility.Collapsed;

        // =========================================================================
        // MODELO DE PRESENTACIÓN CON INDICADORES VISUALES (BADGES)
        // =========================================================================
        private sealed class ItemBusquedaProducto
        {
            public Producto Entidad { get; }

            public ItemBusquedaProducto(Producto entidad)
            {
                Entidad = entidad;

                string? catProp = LeerPropiedad<string>(entidad, "Categoria");
                Categoria = !string.IsNullOrWhiteSpace(catProp)
                    ? catProp
                    : (entidad.EsGranel ? "A granel" : "Abarrotes");

                Activo = LeerPropiedad<bool?>(entidad, "Activo") ?? true;

                // Detección de promoción activa
                bool promoFlag = (LeerPropiedad<bool?>(entidad, "TienePromocion") ?? false)
                                 || (LeerPropiedad<bool?>(entidad, "EnPromocion") ?? false);
                decimal? precioPromo = LeerPropiedad<decimal?>(entidad, "PrecioPromocion");
                TienePromo = promoFlag || (precioPromo.HasValue && precioPromo.Value > 0 && precioPromo.Value < entidad.PrecioVenta);
                TextoPromo = precioPromo.HasValue && precioPromo.Value > 0 && precioPromo.Value < entidad.PrecioVenta
                    ? $"Promo {precioPromo.Value:C2}"
                    : "Promo";

                // Detección de envase retornable y monto de depósito
                int? envaseId = LeerPropiedad<int?>(entidad, "EnvaseRetornableId");
                decimal? depositoDirecto = LeerPropiedad<decimal?>(entidad, "PrecioEnvase");
                var envaseCatalogo = CatalogoEnvasesService.ObtenerPorId(envaseId);

                if (envaseCatalogo != null)
                {
                    TieneEnvase = true;
                    TextoEnvase = $"+ Envase ({envaseCatalogo.PrecioDeposito:C2})";
                }
                else if (depositoDirecto.HasValue && depositoDirecto.Value > 0)
                {
                    TieneEnvase = true;
                    TextoEnvase = $"+ Envase ({depositoDirecto.Value:C2})";
                }
            }

            public string CodigoBarras => Entidad.CodigoBarras;
            public string Nombre => Entidad.Nombre;
            public string Categoria { get; }
            public string UnidadMedida => Entidad.UnidadMedida;
            public decimal StockActual => Entidad.StockActual;
            public decimal PrecioVenta => Entidad.PrecioVenta;
            public bool EsGranel => Entidad.EsGranel;
            public bool Activo { get; }

            public bool SinStock => StockActual <= 0;
            public string StockTexto => SinStock
                ? "0 (Agotado)"
                : (EsGranel ? StockActual.ToString("0.###", CultureInfo.InvariantCulture) : StockActual.ToString("0.##", CultureInfo.InvariantCulture));

            public bool TienePromo { get; }
            public string TextoPromo { get; }
            public Visibility VisibilidadPromo => TienePromo ? Visibility.Visible : Visibility.Collapsed;

            public bool TieneEnvase { get; }
            public string TextoEnvase { get; } = string.Empty;
            public Visibility VisibilidadEnvase => TieneEnvase ? Visibility.Visible : Visibility.Collapsed;

            private static T? LeerPropiedad<T>(object obj, string propName)
            {
                var prop = obj.GetType().GetProperty(propName);
                if (prop == null) return default;
                var val = prop.GetValue(obj);
                return val is T typed ? typed : default;
            }
        }
    }
}
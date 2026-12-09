using System.Windows.Controls;

namespace Acaia.Example.Wpf.Views;

/// <summary>The scan screen: the source, the scan, and the list of scales with their connections.</summary>
public partial class ScanView : UserControl
{
    /// <summary>Creates the view. Its data context is a <see cref="ViewModels.ScanViewModel"/>.</summary>
    public ScanView() => InitializeComponent();
}

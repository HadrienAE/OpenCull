using System.Windows;
using System.Windows.Input;

namespace OpenCull.App;

public partial class InventoryWindow : ThemedWindow
{
    public InventoryWindow()
    {
        InitializeComponent();
        ManageFolders.Click += (_, _) => DialogResult = true;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(); } };
    }
}

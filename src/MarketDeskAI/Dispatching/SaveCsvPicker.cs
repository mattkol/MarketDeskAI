using MarketDeskAI.Core.Abstractions;
using Microsoft.Win32;

namespace MarketDeskAI.Dispatching;

public sealed class SaveCsvPicker : ISaveCsvPicker
{
    public string? PickPath()
    {
        var dialog = new SaveFileDialog { Filter = "CSV files (*.csv)|*.csv", DefaultExt = ".csv", AddExtension = true };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}

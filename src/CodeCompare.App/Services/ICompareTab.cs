namespace CodeCompare.App.Services;

/// <summary>Implemented by the views hosted in tabs of the main window.</summary>
public interface ICompareTab
{
    string Title { get; }
    bool HasUnsavedChanges { get; }

    /// <summary>Re-reads the data from disk and compares again.</summary>
    Task RefreshAsync();

    /// <summary>Re-applies fonts, colors and options after the settings dialog was accepted.</summary>
    void ApplySettings();

    /// <summary>Stops any work in progress (called when the tab is closed).</summary>
    void Shutdown();

    /// <summary>Saves pending modifications. Returns false when the user cancelled.</summary>
    bool SaveAll();
}

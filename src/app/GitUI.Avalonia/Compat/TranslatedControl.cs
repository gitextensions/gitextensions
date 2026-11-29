using Avalonia.Controls;
using Avalonia.Interactivity;
using GitExtensions.Extensibility.Translations;
using GitUI.Compat;

namespace ResourceManager;

/// <summary>
///  Provides translation for Git Extensions <see cref="UserControl"/>s.
/// </summary>
public class TranslatedControl : UserControl, ITranslate
{
    private readonly GitExtensionsControlInitialiser _initialiser;
    private bool _runtimeLoadRaised;
    private bool _disposed;

    // Compiled AXAML preview constructs this root from another assembly.
    public TranslatedControl()
    {
        _initialiser = new GitExtensionsControlInitialiser(this);
    }

    protected bool IsDesignMode => _initialiser.IsDesignMode;

    protected virtual void OnRuntimeLoad()
    {
        // Several twins prepare their native content at an earlier attachment or command-source boundary.
        _runtimeLoadRaised = true;
    }

    // Avalonia raises Loaded after layout. Keep the source Load callback after the native event subscribers.
    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        if (IsLoaded && !_runtimeLoadRaised && !IsDesignMode && IsRuntimeLoadReady)
        {
            OnLoad(e);
        }
    }

    protected override void OnUnloaded(RoutedEventArgs e)
    {
        _runtimeLoadRaised = false;
        base.OnUnloaded(e);
    }

    protected virtual bool IsRuntimeLoadReady => true;

    protected virtual void OnLoad(EventArgs e)
    {
        if (!IsDesignMode)
        {
            _runtimeLoadRaised = true;
            OnRuntimeLoad();
        }
    }

    /// <summary>Performs post-initialisation tasks such as translation.</summary>
    /// <remarks>
    /// <para>Subclasses must ensure this method is called in their constructor, ideally as the final statement.</para>
    /// <para>Requiring this extra life-cycle event allows preparing the UI after any call to <c>InitializeComponent</c>,
    /// but before it is show. The WinForms <c>UserControl.Load</c> event occurs too late for operations that effect layout.</para>
    /// </remarks>
    // Provides XLF translation for Avalonia controls. Translation category and item keys remain
    // the WinForms type and field names, so the existing language files apply unchanged.
    protected void InitializeComplete()
    {
        _initialiser.InitializeComplete();
    }

    void IDisposable.Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    // Avalonia has no Control.Dispose(bool); retain the original virtual cleanup chain for IDisposable consumers.
    protected virtual void Dispose(bool disposing)
    {
    }

    public virtual void AddTranslationItems(ITranslation translation)
    {
        AvaloniaTranslationUtils.AddTranslationItemsFromFields(GetType().Name, this, translation);
    }

    public virtual void TranslateItems(ITranslation translation)
    {
        AvaloniaTranslationUtils.TranslateItemsFromFields(GetType().Name, this, translation);
    }
}

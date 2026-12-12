using Avalonia.Controls;
using GitCommands;
using GitExtensions.Extensibility.Translations;
using GitUI.Compat;

namespace ResourceManager;

internal sealed class GitExtensionsControlInitialiser
{
    private readonly ITranslate _translate;

    // Indicates whether the initialisation has been signalled as complete.
    private bool _initialiseCompleteCalled;

    public GitExtensionsControlInitialiser(GitExtensionsFormBase form)
    {
        _translate = form;

        // Avalonia exposes the first window load through Opened.
        form.Opened += LoadHandler;
    }

    public GitExtensionsControlInitialiser(TranslatedControl control)
    {
        _translate = control;
        control.Loaded += LoadHandler;
    }

    /// <summary>
    /// Indicates whether code is running as part of an IDE designer, such as the Avalonia previewer.
    /// </summary>
    public bool IsDesignMode => Design.IsDesignMode;

    public void InitializeComplete()
    {
        if (!IsDesignMode)
        {
            if (_initialiseCompleteCalled)
            {
                throw new InvalidOperationException($"{nameof(InitializeComplete)} already called.");
            }

            _initialiseCompleteCalled = true;
        }

        // Avalonia applies the configured font through application styles.
        Control control = (Control)_translate;
        Translator.Translate(_translate, AppSettings.CurrentTranslation);
        AvaloniaTranslationUtils.RemoveTextBlockMnemonicMarkers(control);
        InputAccessibility.Apply(control);
    }

    private void LoadHandler(object? control, EventArgs e)
    {
        if (!IsDesignMode && !_initialiseCompleteCalled)
        {
            throw new InvalidOperationException($"{control?.GetType().Name} must call {nameof(InitializeComplete)} in its constructor, ideally as the final statement.");
        }
    }
}

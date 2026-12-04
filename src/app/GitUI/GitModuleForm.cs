using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUI.Infrastructure.Telemetry;
using GitUI.ScriptsEngine;
using ResourceManager;

namespace GitUI;

// NOTE do not make this class abstract as it breaks the WinForms designer in VS

/// <summary>Base <see cref="Form"/> that provides access to <see cref="GitModule"/> and <see cref="IGitUICommands"/>.</summary>
public class GitModuleForm : GitExtensionsForm, IGitUICommandsSource, IGitModuleForm, IScriptOptionsForm
{
    private bool _isReactivation;
    private IHotkeySettingsLoader? _hotkeySettingsLoader;
    private IServiceProvider? _moduleServices;
    private IScriptsRunner? _scriptsRunner;
    private IGitUICommands? _uiCommands;

    /// <inheritdoc />
    public event EventHandler<GitUICommandsChangedEventArgs>? UICommandsChanged;

    /// <summary>
    /// Indicates that the process is run by unit tests runner.
    /// </summary>
    internal static bool IsUnitTestActive { get; set; }

    public IHotkeySettingsLoader HotkeySettingsReader
    {
        get => _hotkeySettingsLoader ?? throw new InvalidOperationException($"{GetType().FullName} was constructed incorrectly.");
        private set => _hotkeySettingsLoader = value;
    }

    public IScriptsRunner ScriptsRunner
    {
        get => _scriptsRunner ?? throw new InvalidOperationException($"{GetType().FullName} was constructed incorrectly.");
        private set => _scriptsRunner = value;
    }

    /// <inheritdoc />
    [Browsable(false)]
    public IGitUICommands UICommands
    {
        get
        {
            // If this exception is seen, it might be because the parameterless constructor was called.
            // That constructor is only for use by the VS designer, and translation unit tests.
            // Using it at run time is an error.
            // If no IGitUICommands instance has been passed to the protected ctor on purpose,
            // the properties UICommands and Module must not be accessed.
            return _uiCommands
                   ?? throw new InvalidOperationException(
                       $"{nameof(UICommands)} is null. {GetType().FullName} was constructed incorrectly.");
        }
        protected set
        {
            ArgumentNullException.ThrowIfNull(value);

            IGitUICommands? oldCommands = _uiCommands;
            _uiCommands = value;

            _hotkeySettingsLoader = ServiceProvider.GetRequiredService<IHotkeySettingsLoader>();
            _scriptsRunner = ServiceProvider.GetRequiredService<IScriptsRunner>();

            OnUICommandsChanged(new GitUICommandsChangedEventArgs(oldCommands));
        }
    }

    /// <summary>
    ///  Gets the current instance of the git module.
    /// </summary>
    [Browsable(false)]
    public IGitModule Module => UICommands.Module;

    /// <summary>
    ///  Gets services that follow this form's repository across navigation.
    /// </summary>
    protected override IServiceProvider ServiceProvider => _moduleServices ??= ServiceContainerRegistry.CreateModuleServices(this, () => UICommands);

    [Obsolete("For VS designer and translation test only. Do not remove.")]
    protected GitModuleForm()
    {
        if (!IsDesignMode && !IsUnitTestActive)
        {
            throw new InvalidOperationException(
                "This constructor is only to be called by the Visual Studio designer, and the translation unit tests.");
        }
    }

    protected GitModuleForm(IGitUICommands? commands, bool enablePositionRestore)
        : base(enablePositionRestore)
    {
        if (commands is null && _uiCommands is null)
        {
            // In some cases we may want to initialise a form without a module,
            // e.g. a process dialog that executes a git command which is completely self contained.
        }
        else
        {
            UICommands = commands!;
        }

        DiagnosticsClient.TrackPageView(GetType().FullName!);
    }

    protected GitModuleForm([NotNull] IGitUICommands commands)
        : this(commands, enablePositionRestore: true)
    {
    }

    protected override bool ExecuteCommand(int command)
    {
        return ExecuteScriptCommand()
            || base.ExecuteCommand(command);

        bool ExecuteScriptCommand()
        {
            IScriptsManager scriptsManager = ServiceProvider.GetRequiredService<IScriptsManager>();
            ScriptInfo? scriptInfo = scriptsManager.GetScript(command);
            if (scriptInfo is null)
            {
                return false;
            }

            _ = ScriptsRunner.RunScript(scriptInfo, owner: this, UICommands, GetScriptOptionsProvider());
            return true;
        }
    }

    public virtual IScriptOptionsProvider GetScriptOptionsProvider()
    {
        return ScriptOptionsProviderBase.Default;
    }

    protected override void OnApplicationActivated()
    {
        base.OnApplicationActivated();

        if (_isReactivation && _uiCommands is IGitUICommands uiCommands)
        {
            uiCommands.Module.InvalidateGitSettings();
        }
        else
        {
            _isReactivation = true;
        }
    }

    protected virtual void OnUICommandsChanged(GitUICommandsChangedEventArgs e)
    {
        UICommandsChanged?.Invoke(this, e);
    }

    public override bool TryGetUICommands([NotNullWhen(returnValue: true)] out IGitUICommands? commands)
    {
        commands = UICommands;
        return commands is not null;
    }
}

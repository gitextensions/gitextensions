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
    private IServiceProvider? _moduleServices;
    private CommandBindings? _commandBindings;
    private IGitUICommands? _uiCommands;

    /// <inheritdoc />
    public event EventHandler<GitUICommandsChangedEventArgs>? UICommandsChanged;

    /// <summary>
    /// Indicates that the process is run by unit tests runner.
    /// </summary>
    internal static bool IsUnitTestActive { get; set; }

    protected override IHotkeySettingsLoader? HotkeySettingsLoader => _commandBindings?.Hotkeys;
    public IHotkeySettingsLoader HotkeySettingsReader => HotkeySettingsLoader ?? throw new InvalidOperationException($"{GetType().FullName} was constructed incorrectly.");
    public IScriptsRunner ScriptsRunner => Bindings.Runner;

    /// <summary>
    ///  Gets the scripts available to this form.
    /// </summary>
    protected IScriptsManager ScriptsManager => Bindings.Scripts;

    private CommandBindings Bindings => _commandBindings ?? throw new InvalidOperationException($"{GetType().FullName} has no commands.");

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

            // Some forms start without commands. Bind only on first assignment, not on repository navigation.
            _commandBindings ??= new CommandBindings(ServiceProvider);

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
        // A self-contained process dialog can be initialized without repository commands.
        if (commands is not null)
        {
            UICommands = commands;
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
            ScriptInfo? scriptInfo = ScriptsManager.GetScript(command);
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

    private sealed class CommandBindings
    {
        public CommandBindings(IServiceProvider services)
        {
            Hotkeys = services.GetRequiredService<IHotkeySettingsLoader>();
            Runner = services.GetRequiredService<IScriptsRunner>();
            Scripts = services.GetRequiredService<IScriptsManager>();
        }

        public IHotkeySettingsLoader Hotkeys { get; }
        public IScriptsRunner Runner { get; }
        public IScriptsManager Scripts { get; }
    }
}

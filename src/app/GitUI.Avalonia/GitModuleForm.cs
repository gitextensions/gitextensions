using System.Diagnostics.CodeAnalysis;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUI.CommandsDialogs;
using GitUI.Infrastructure.Telemetry;
using GitUI.ScriptsEngine;
using ResourceManager;
using ResourceManager.Hotkey;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI;

/// <summary>Base <see cref="Avalonia.Controls.Window"/> that provides access to <see cref="GitCommands.GitModule"/> and <see cref="IGitUICommands"/>.</summary>
public class GitModuleForm : GitExtensionsForm, IGitUICommandsSource, ResourceManager.IGitModuleForm, IScriptOptionsForm
{
    private bool _isReactivation;
    private IHotkeySettingsLoader? _hotkeySettingsLoader;
    private IScriptsRunner? _scriptsRunner;
    private IReadOnlyList<HotkeyCommand> _scriptHotkeys = [];
    private bool _scriptHotkeysLoaded;
    private IGitUICommands? _uiCommands;

    /// <inheritdoc />
    public event EventHandler<GitUICommandsChangedEventArgs>? UICommandsChanged;

    /// <summary>
    /// Indicates that the process is run by unit tests runner.
    /// </summary>
    internal static bool IsUnitTestActive { get; set; }

    public IHotkeySettingsLoader HotkeySettingsReader
        => _hotkeySettingsLoader ??= UICommands.GetRequiredService<IHotkeySettingsLoader>();

    public IScriptsRunner ScriptsRunner
        => _scriptsRunner ??= UICommands.GetRequiredService<IScriptsRunner>();

    /// <inheritdoc />
    public IGitUICommands UICommands
    {
        // If this exception is seen, it might be because the parameterless constructor was called.
        // That constructor is only for use by the Avalonia previewer, and translation unit tests.
        // Using it at run time is an error.
        // If no IGitUICommands instance has been passed to the protected ctor on purpose,
        // the properties UICommands and Module must not be accessed.
        get => _uiCommands
            ?? throw new InvalidOperationException($"{nameof(UICommands)} is null. {GetType().FullName} was constructed incorrectly.");
        protected set
        {
            ArgumentNullException.ThrowIfNull(value);
            IGitUICommands? oldCommands = _uiCommands;
            _uiCommands = value;
            _hotkeySettingsLoader = null;
            _scriptsRunner = null;
            _scriptHotkeysLoaded = false;
            OnUICommandsChanged(new GitUICommandsChangedEventArgs(oldCommands));
        }
    }

    /// <summary>
    ///  Gets the current instance of the git module.
    /// </summary>
    public IGitModule Module => UICommands.Module;

    /// <summary>For the visual designer and construction tests only, like WinForms.</summary>
    protected GitModuleForm()
    {
        if (!IsDesignMode && !IsUnitTestActive)
        {
            throw new InvalidOperationException(
                "This constructor is only to be called by the Avalonia previewer, and the translation unit tests.");
        }
    }

    protected GitModuleForm(IGitUICommands? commands, bool enablePositionRestore)
        : base(enablePositionRestore)
    {
        // In some cases we may want to initialise a form without a module,
        // e.g. a process dialog that executes a git command which is completely self contained.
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
            IScriptsManager scriptsManager = UICommands.GetRequiredService<IScriptsManager>();
            ScriptInfo? scriptInfo = scriptsManager.GetScript(command);
            if (scriptInfo is null)
            {
                return false;
            }

            _ = ScriptsRunner.RunScript(scriptInfo, owner: this, UICommands, GetScriptOptionsProvider());
            return true;
        }
    }

    public override bool ProcessHotkey(WinFormsShims.Keys keyData)
    {
        if (!HotkeysEnabled)
        {
            return false;
        }

        if (base.ProcessHotkey(keyData))
        {
            return true;
        }

        if (!_scriptHotkeysLoaded)
        {
            ReloadScriptHotkeys();
        }

        // Avalonia reports modifier-only and unsupported key events as None; they are not assignable script hotkeys.
        if (keyData == WinFormsShims.Keys.None)
        {
            return false;
        }

        HotkeyCommand? hotkey = _scriptHotkeys.FirstOrDefault(command => command.KeyData == keyData);
        return hotkey is not null && ExecuteCommand(hotkey.CommandCode);
    }

    protected void ReloadScriptHotkeys()
    {
        _scriptHotkeys = UICommands.GetService(typeof(IHotkeySettingsLoader)) is IHotkeySettingsLoader loader
            ? loader.LoadHotkeys(FormSettings.HotkeySettingsName)
            : [];
        _scriptHotkeysLoaded = true;
    }

    public virtual IScriptOptionsProvider GetScriptOptionsProvider()
        => ScriptOptionsProviderBase.Default;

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
        commands = _uiCommands;
        return commands is not null;
    }
}

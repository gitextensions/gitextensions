using System.Diagnostics;
using System.Text;
using GitCommands;
using GitCommands.Config;
using GitCommands.Git;
using GitCommands.Settings;
using GitCommands.Utils;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitUI;

namespace CommonTestUtils;

public sealed partial class GitModuleTestHelper : IDisposable
{
    private readonly string _repositoryName;

    /// <summary>
    /// Gets the module.
    /// </summary>
    public GitModule Module { get; }

    /// <summary>
    /// Gets the temporary path where test repositories will be created for integration tests.
    /// </summary>
    public string TemporaryPath { get; }

    /// <summary>
    /// Creates a throw-away new repository in a temporary location.
    /// </summary>
    public GitModuleTestHelper(string repositoryName = "repo1")
        : this(repositoryName, FileSystemUtility.GetTemporaryPath(), useExisting: false)
    {
    }

    /// <summary>
    /// Creates a wrapper for a throw-away repository in a temporary location.
    /// The caller must supply the path to the directory containing the
    /// repository in <paramref name="temporaryPath"/> and the name for the
    /// repository, which will be a subdirectory of <paramref name="temporaryPath"/>,
    /// in <paramref name="repositoryName"/>. If <paramref name="useExisting"/>
    /// is false, then the temporary path must not exist, and it will be
    /// created and the specified repository initialized within it. If
    /// <paramref name="useExisting"/> is true, then the temporary repository
    /// must already exist with the specified name in the specified temporary
    /// path.
    /// </summary>
    internal GitModuleTestHelper(string repositoryName, string temporaryPath, bool useExisting)
    {
        TemporaryPath = temporaryPath;

        _repositoryName = repositoryName;

        string path = Path.Combine(TemporaryPath, repositoryName);

        GitModule module;

        IGitExecutorProvider executorProvider = new GitExecutorProvider(new GitDirectoryResolver());

        if (useExisting)
        {
            if (!Directory.Exists(path))
            {
                throw new ArgumentException($"Repository '{path}' does not exist", nameof(repositoryName));
            }

            module = new(executorProvider, path);
        }
        else
        {
            if (Directory.Exists(path))
            {
                throw new InvalidOperationException($"A repository already exists at path: '{path}'");
            }

            Directory.CreateDirectory(path);

            module = new(executorProvider, path);
            module.Init(bare: false, shared: false);

            // Don't assume global user/email
            SetRepoConfig(module);

            // Stage operations may fail due to different line endings, so want only warning and not a fatal error
            //
            //  fatal: LF would be replaced by CRLF in .gitmodules
            //         Failed to register submodule 'repo2'
            module.SetSetting("core.safecrlf", "false");
        }

        Module = module;
    }

    /// <summary>
    /// Adds 'subModuleHelper' as a submodule of the current subModuleHelper.
    /// </summary>
    /// <param name="subModuleHelper">GitModuleTestHelper to add as a submodule of this.</param>
    /// <param name="path">Relative submodule path.</param>
    public void AddSubmodule(GitModuleTestHelper subModuleHelper, string path)
    {
        // Submodules require at least one commit
        subModuleHelper.Module.GitExecutable.GetOutput(@"commit --allow-empty -m ""Initial empty commit""");

        // Ensure config is set to allow file submodules
        string fileEnabled = Module.GetEffectiveSetting(SettingKeyString.AllowFileProtocol);
        fileEnabled.Should().Be("always");

        // Even though above is set, adding a file protocol submodule fails unless -c... is used for protocol.file.allow config.
        IEnumerable<GitConfigItem> cfgs = Commands.GetAllowFileConfig();

        ExecutionResult result = Module.GitExecutable.Execute(Commands.AddSubmodule(subModuleHelper.Module.WorkingDir.ToPosixPath(), path, null!, true, cfgs));
        Debug.WriteLine(result.AllOutput);

        Module.GitExecutable.GetOutput(@"commit -am ""Add submodule""");
    }

    public GitModuleTestSnapshot CaptureSnapshot()
        => new(_repositoryName, TemporaryPath);

    /// <summary>
    /// Creates a new file, writes the specified string to the file, and then closes the file.
    /// If the target file already exists, it is overwritten.
    /// </summary>
    /// <returns>The path to the newly created file.</returns>
    public string CreateFile(string parentDir, string fileName, string fileContent)
    {
        EnsureCreatedInTempFolder(parentDir);
        if (!Directory.Exists(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        string filePath = Path.Combine(parentDir, fileName);
        File.WriteAllText(filePath, fileContent ?? string.Empty);

        return filePath;
    }

    /// <summary>
    /// Creates a new file under the working folder to the specified directory,
    /// writes the specified string to the file and then closes the file.
    /// If the target file already exists, it is overwritten.
    /// </summary>
    /// <returns>The path to the newly created file.</returns>
    public string CreateRepoFile(string fileRelativePath, string fileName, string fileContent)
    {
        if (Path.IsPathRooted(fileRelativePath))
        {
            throw new ArgumentException("Relative path expected", nameof(fileRelativePath));
        }

        string parentDir = Path.Combine(Module.WorkingDir, fileRelativePath);
        EnsureCreatedInTempFolder(parentDir);

        return CreateFile(parentDir, fileName, fileContent);
    }

    /// <summary>
    /// Creates a new file to the root of the working folder,
    /// writes the specified string to the file and then closes the file.
    /// If the target file already exists, it is overwritten.
    /// </summary>
    /// <returns>The path to the newly created file.</returns>
    public string CreateRepoFile(string fileName, string fileContent)
    {
        return CreateRepoFile("", fileName, fileContent);
    }

    public string DeleteRepoFile(string fileName)
    {
        string parentDir = Module.WorkingDir;
        string filePath = Path.Combine(parentDir, fileName);
        if (!Directory.Exists(parentDir))
        {
            return filePath;
        }

        if (File.Exists(filePath))
        {
            File.Delete(filePath);
        }

        return filePath;
    }

    public void Dispose()
    {
        try
        {
            // if settings have been set, the corresponding local config file is in the directory
            // we want to delete, so we need to make sure the timers that will try to auto-save there
            // are stopped before actually deleting, else the timers will throw on a background thread.
            // Note that the intermittent failures mentioned below are likely related too.
            if (Module.GetTestAccessor().EffectiveSettings is not null)
            {
                if (!ThreadHelper.HasJoinableTaskContext)
                {
                    Trace.WriteLine($"{nameof(ThreadHelper)}{nameof(ThreadHelper.JoinableTaskContext)} should not be null if {nameof(Module.EffectiveSettings)} exist! Disposing too late?");
                }
                else
                {
                    Module.EffectiveSettings.SettingsCache.Dispose();
                }
            }

            RegisterAfterTestCleanUp();
        }
        catch
        {
            // Do nothing.
        }
    }

    private void EnsureCreatedInTempFolder(string path)
    {
        if (!path.StartsWith(TemporaryPath))
        {
            throw new ArgumentException("The given module does not belong to this helper.");
        }
    }

    /// <summary>
    /// Updates and inits submodules recursively, returning all submodule Modules
    /// </summary>
    /// <returns>All submodule Modules</returns>
    public IEnumerable<IGitModule> GetSubmodulesRecursive()
    {
        IEnumerable<GitConfigItem> configs = Commands.GetAllowFileConfig();
        ArgumentString args = Commands.SubmoduleUpdate(name: null, configs: configs);

        Module.GitExecutable.Execute(args);
        IReadOnlyList<string> paths = Module.GetSubmodulesLocalPaths(recursive: true);
        IGitExecutorProvider executorProvider = new GitExecutorProvider(new GitDirectoryResolver());
        return paths.Select(path =>
        {
            GitModule module = new(executorProvider, Path.Combine(Module.WorkingDir, path).ToNativePath());
            SetRepoConfig(module);
            return module;
        });
    }

    /// <summary>
    /// Set dummy user and email locally for the module along with specific tests configs, no global setting in AppVeyor
    /// Must also be set on the submodule, local settings are not included when adding it
    /// </summary>
    private static void SetRepoConfig(GitModule module)
    {
        GitConfigSettings localSettings = new(module.GitExecutable, GitSettingLevel.Local);
        localSettings.SetValue(SettingKeyString.UserName, "author");
        localSettings.SetValue(SettingKeyString.UserEmail, "author@mail.com");
        new GitEncodingSettingsSetter(localSettings).FilesEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        localSettings.SetValue(SettingKeyString.AllowFileProtocol, "always"); // git version 2.38.1 and later disabled file protocol by default
        localSettings.Save();
    }
}

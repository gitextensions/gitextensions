using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using GitUI;
using Microsoft.VisualStudio.Composition;

namespace GitUIPluginInterfaces;

public static class ManagedExtensibility
{
    private static readonly ConcurrentDictionary<Assembly, byte> _userPluginAssemblies = new(ReferenceEqualityComparer.Instance);
    private static ComposableCatalog? _aggregateCatalog;
    private static Lazy<ExportProvider>? _exportProvider;

    /// <summary>
    /// Gets a root path where user installed plugins are located.
    /// </summary>
    public static string? UserPluginsPath { get; private set; }

    /// <summary>
    /// Sets a root path to a folder where user plugins are located.
    /// </summary>
    /// <param name="userPluginsPath">A root path to a folder where user plugins are located.</param>
    public static void SetUserPluginsPath(string? userPluginsPath)
    {
        if (UserPluginsPath is not null)
        {
            throw new InvalidOperationException("The user plugins path has already been initialized.");
        }

        UserPluginsPath = userPluginsPath;
    }

    private static Lazy<ExportProvider> GetOrCreateLazyExportProvider(string? applicationDataFolder)
    {
        Lazy<ExportProvider>? lazyExportProvider = Volatile.Read(ref _exportProvider);
        if (lazyExportProvider is null)
        {
            string? capturedApplicationDataFolder = applicationDataFolder;
            Lazy<ExportProvider> newLazyExportProvider = new(() => CreateExportProvider(capturedApplicationDataFolder), LazyThreadSafetyMode.ExecutionAndPublication);
            lazyExportProvider = Interlocked.CompareExchange(ref _exportProvider, newLazyExportProvider, null) ?? newLazyExportProvider;
        }

        return lazyExportProvider;
    }

    private static ExportProvider CreateExportProvider(string? applicationDataFolder)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();

        string defaultPluginsPath = Path.Join(new FileInfo(Application.ExecutablePath).Directory!.FullName, "Plugins");
        string? userPluginsPath = UserPluginsPath;

        // The plugins that are bundled up with the app must follow this naming convention: GitExtensions.Plugins.*.dll
        IEnumerable<FileInfo> pluginFiles = PluginsPathScanner.GetFiles(defaultPluginsPath).Where(f => f.Name.StartsWith("GitExtensions.Plugins."));

        // Custom plugins must follow this naming convention: GitExtensions.*.dll
        IEnumerable<FileInfo> userPluginFiles = PluginsPathScanner.GetFiles(userPluginsPath).Where(f => f.Name.StartsWith("GitExtensions."));

        string cacheFile = Path.Combine(applicationDataFolder ?? "ignored", "Plugins", "composition.cache");
        IExportProviderFactory exportProviderFactory;
        if (applicationDataFolder is not null && File.Exists(cacheFile))
        {
            using FileStream cacheStream = File.OpenRead(cacheFile);
            exportProviderFactory = ThreadHelper.JoinableTaskFactory.Run(() => new CachedComposition().LoadExportProviderFactoryAsync(cacheStream, Resolver.DefaultInstance));
        }
        else
        {
            Assembly[] assemblies = [.. pluginFiles.Select(file => TryLoadAssembly(file, isUserPlugin: false))
                                               .Concat(userPluginFiles.Select(file => TryLoadAssembly(file, isUserPlugin: true)))
                                               .WhereNotNull()];

            PartDiscovery? discovery = PartDiscovery.Combine(
                new AttributedPartDiscoveryV1(Resolver.DefaultInstance),
                new AttributedPartDiscovery(Resolver.DefaultInstance, isNonPublicSupported: true));
            DiscoveredParts? parts = ThreadHelper.JoinableTaskFactory.Run(() => discovery.CreatePartsAsync(assemblies));
            ComposableCatalog catalog = ComposableCatalog.Create(Resolver.DefaultInstance)
                .AddCatalog(_aggregateCatalog!)
                .AddParts(parts);

            CompositionConfiguration configuration = CompositionConfiguration.Create(catalog.WithCompositionService());
            RuntimeComposition runtimeComposition = RuntimeComposition.CreateRuntimeComposition(configuration);
            if (applicationDataFolder is not null)
            {
#if false // Composition caching currently disabled
                Directory.CreateDirectory(Path.Combine(applicationDataFolder, "Plugins"));
                using FileStream cacheStream = File.OpenWrite(cacheFile);
                ThreadHelper.JoinableTaskFactory.Run(() => new CachedComposition().SaveAsync(runtimeComposition, cacheStream));
#endif
            }

            exportProviderFactory = runtimeComposition.CreateExportProviderFactory();
        }

        return exportProviderFactory.CreateExportProvider();

        static Assembly? TryLoadAssembly(FileInfo file, bool isUserPlugin)
        {
            try
            {
                Assembly assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(file.FullName);

                // Eagerly validate that all types in the assembly can be resolved.
                // Outdated plugins targeting an incompatible interface version succeed
                // at load time but throw ReflectionTypeLoadException here when any
                // referenced type cannot be found in the currently loaded dependencies.
                _ = assembly.GetTypes();

                // The load context may have already resolved this identity from a different path.
                if (isUserPlugin && string.Equals(assembly.Location, file.FullName, StringComparison.OrdinalIgnoreCase))
                {
                    _userPluginAssemblies.TryAdd(assembly, value: default);
                }

                return assembly;
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Failed to load plugin {file.FullName}: {ex}");
                return null;
            }
        }
    }

    public static void Initialise(IReadOnlyCollection<Assembly>? assemblies = null, string? userPluginsPath = null)
    {
        AppDomain.CurrentDomain.AssemblyResolve += CurrentDomain_AssemblyResolve;
        SetUserPluginsPath(userPluginsPath);

        DiscoveredParts? parts = null;
        if (assemblies is not null && assemblies.Count > 0)
        {
            PartDiscovery? discovery = PartDiscovery.Combine(
              new AttributedPartDiscoveryV1(Resolver.DefaultInstance),
              new AttributedPartDiscovery(Resolver.DefaultInstance, isNonPublicSupported: true));
            parts = ThreadHelper.JoinableTaskFactory.Run(() => discovery.CreatePartsAsync(assemblies));
        }

        ComposableCatalog? catalog = ComposableCatalog.Create(Resolver.DefaultInstance);

        if (parts is not null)
        {
            catalog = catalog.AddParts(parts);
        }

        _aggregateCatalog = catalog;
    }

    public static IEnumerable<Lazy<T>> GetExports<T>()
    {
        return GetOrCreateLazyExportProvider(null).Value.GetExports<T>();
    }

    public static IEnumerable<Lazy<T, TMetadataView>> GetExports<T, TMetadataView>()
    {
        return GetOrCreateLazyExportProvider(null).Value.GetExports<T, TMetadataView>();
    }

    /// <summary>
    ///  Determines whether the assembly was discovered and loaded from the user plugins directory.
    /// </summary>
    public static bool IsUserPluginAssembly(Assembly assembly)
        => _userPluginAssemblies.ContainsKey(assembly);

    public static void SetTestExportProvider(ExportProvider exportProvider)
    {
        _exportProvider = new Lazy<ExportProvider>(() => exportProvider);
    }

    /// <summary>
    /// Workaround for not working assembly probing in MEF.
    /// Some plugins have third-party dependencies.
    /// True way to load dependencies from subfolders is probing in app config.
    /// But there is known issue (https://stackoverflow.com/questions/20306892/mef-plugin-application-without-probing-config-or-assembly-resolve-event)
    /// Until it'll be fixed, we trying to find dependent assembly in the same plugin folder.
    /// </summary>
    private static Assembly? CurrentDomain_AssemblyResolve(object? sender, ResolveEventArgs args)
    {
        try
        {
            if (args.RequestingAssembly is null)
            {
                return null;
            }

            string? fullName = Directory.GetParent(args.RequestingAssembly.Location)?.FullName;
            if (fullName is null)
            {
                return null;
            }

            string? dll = Directory.GetFiles(fullName)
                .FirstOrDefault(f =>
                {
                    string? fileDescription = FileVersionInfo.GetVersionInfo(f).FileDescription;

                    return fileDescription is not null && args.Name.StartsWith(fileDescription);
                });
            return dll is null ? null : AssemblyLoadContext.Default.LoadFromAssemblyPath(dll);
        }
        catch
        {
            return null;
        }
    }
}

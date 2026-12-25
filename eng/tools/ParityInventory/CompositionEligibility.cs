using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GitExtensions.ParityInventory;

// parity-scaffolding: Checks whether the shared control and runtime proofs apply to a mapped component.
internal static partial class CompositionEligibility
{
    private const string AvaloniaNamespace = "https://github.com/avaloniaui";
    private const string XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";
    private const string DesignNamespace = "http://schemas.microsoft.com/expression/blend/2008";
    private const string CompatibilityNamespace = "http://schemas.openxmlformats.org/markup-compatibility/2006";

    private static readonly HashSet<string> LayoutElements = new(StringComparer.Ordinal)
    {
        "Border", "Canvas", "ColumnDefinition", "ContentPresenter", "Decorator", "DockPanel",
        "Grid", "GridExtensions", "Image", "ItemsPresenter", "Panel", "RowDefinition",
        "Separator", "StackPanel", "TextBlock", "UserControl", "Viewbox", "WrapPanel",
    };

    private static readonly HashSet<string> OverrideMembers = new(StringComparer.Ordinal)
    {
        "Background", "BorderBrush", "BorderThickness", "CaretBrush", "ControlTemplate", "ControlTheme", "CornerRadius",
        "FocusAdorner", "FontFamily", "FontStyle", "FontWeight", "Foreground", "IsPressed", "ItemContainerTheme", "ItemTemplate", "Opacity", "OpacityMask",
        "PseudoClasses", "RequestedThemeVariant", "Resources", "SelectionBrush", "SelectionForegroundBrush", "Style", "Styles",
        "StyleKeyOverride", "Template", "Theme", "Transitions",
    };

    private static readonly HashSet<string> NativeMembers = new(StringComparer.Ordinal)
    {
        "AppPlatform", "ApplicationActivation", "Clipboard", "ClipboardUtil", "DllImport", "DllImportAttribute", "FileSystem",
        "FileSystemAvatarCache", "FileSystemPath", "FileSystemWatcher", "ForceActivate", "GetEnvironmentVariable", "GetFolderPath", "GetTempFileName", "GetTempPath", "GitExecutable", "HostGitExecutable",
        "IClipboard", "IFileSystem", "IHostProcessLauncher", "ILocalFileSystem", "IStorageProvider",
        "Launcher", "LibSecret", "LibraryImport", "LibraryImportAttribute", "LinuxDesktopBackend", "LocalRepositoryHistory", "NativeLibrary", "NativePicker", "OperatingSystem", "OSVersion", "OsShellUtil",
        "OpenFolder", "OpenUri", "OpenUrl", "OSPlatform", "PlatformHandle", "PlatformID", "PlatformImpl", "PlatformServices", "PlatformSettings",
        "Plink", "ProcessStartInfo", "PuttyTools",
        "RunDetached", "RunGitCmd", "RunGitCommand", "RunGitCommandAsync", "RuntimeInformation", "RuntimePlatform", "ShellExecute", "SpecialFolder", "StartProcess",
        "ScreenFromWindow", "Screens", "SetEnvironmentVariable", "ShellCatalog", "StorageProvider", "SupportedOSPlatform", "SupportedOSPlatformAttribute",
        "TaskbarManager", "TaskbarProgress", "TerminalLauncher", "Topmost", "TryGetPlatformHandle", "UnsupportedOSPlatform", "UnsupportedOSPlatformAttribute", "WindowsIdentity", "WindowsPrincipal",
    };

    private static readonly HashSet<string> NativeTypes = new(StringComparer.Ordinal)
    {
        "Directory", "DirectoryInfo", "DriveInfo", "File", "FileInfo", "FileStream",
        "FileSystemInfo", "Graphics", "Path", "Process", "Registry", "RegistryKey", "Screen", "StreamReader", "StreamWriter",
    };

    // The structural sweep compares same-named types. A record, enum or renamed type may still
    // supply its entire platform surface in a single non-partial declaration.
    internal static bool IsSelfContainedDeclaration(string text)
    {
        CompilationUnitSyntax unit = CSharpSyntaxTree.ParseText(text).GetCompilationUnitRoot();
        BaseTypeDeclarationSyntax[] declarations = [.. unit.DescendantNodes().OfType<BaseTypeDeclarationSyntax>()];
        return !unit.ContainsDiagnostics && !unit.ContainsDirectives
            && declarations.Count(type => type.Parent is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax) == 1
            && declarations.All(type => !type.Modifiers.Any(SyntaxKind.PartialKeyword));
    }

    internal static CompositionDecision Check(
        IReadOnlyDictionary<string, string> files,
        IReadOnlyDictionary<string, CompositionControl> controls,
        IReadOnlySet<string> verifiedFamilies,
        IReadOnlySet<string> mappedViews,
        ReadOnlySpan<byte> linkedImage = default)
    {
        SortedSet<string> families = new(StringComparer.Ordinal);
        SortedSet<string> viewIssues = new(StringComparer.Ordinal);
        SortedSet<string> platformIssues = new(StringComparer.Ordinal);
        List<PlatformSite> sites = [];
        foreach ((string path, string text) in files)
        {
            if (path.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase))
            {
                CheckMarkup(path, text);
            }
            else if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                CheckCode(path, text);
            }
            else
            {
                viewIssues.Add($"{path} has no control-family inspection for this file type.");

                // A linked PNG with no code parts cannot call the platform. The renderer is a separate mapping.
                if (files.Count != 1 || !path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                    || !linkedImage.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82 })
                    || !linkedImage.EndsWith(new byte[] { 0, 0, 0, 0, 73, 69, 78, 68, 174, 66, 96, 130 }))
                {
                    platformIssues.Add($"{path} has no platform inspection for this file type.");
                }
            }
        }

        return new CompositionDecision([.. families], [.. viewIssues], [.. platformIssues], sites);

        void CheckControl(string path, string key, IEnumerable<string> classes)
        {
            if (!controls.TryGetValue(key, out CompositionControl? control))
            {
                viewIssues.Add($"{path} uses {key} without a reviewed control family.");
                return;
            }

            families.Add(control.Family);
            if (!verifiedFamilies.Contains(control.Family))
            {
                viewIssues.Add($"{path} uses {control.Family}, whose native matrix is open.");
            }

            foreach (string styleClass in classes.Except(control.StyleClasses, StringComparer.Ordinal))
            {
                viewIssues.Add($"{path} gives {key} the unreviewed shared style class {styleClass}.");
            }
        }

        void CheckMarkup(string path, string text)
        {
            XDocument document = XDocument.Parse(text, LoadOptions.SetLineInfo);
            foreach (XElement element in document.Root!.DescendantsAndSelf())
            {
                if (element.AncestorsAndSelf().Any(ancestor => ancestor.Name.NamespaceName == DesignNamespace))
                {
                    continue;
                }

                string location = $"{path}:{((IXmlLineInfo)element).LineNumber}";
                string name = element.Name.LocalName;
                string ns = element.Name.NamespaceName;
                string[] classes = (element.Attribute("Classes")?.Value ?? string.Empty)
                    .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (name.Contains('.', StringComparison.Ordinal))
                {
                    if (OverrideMembers.Contains(name[(name.LastIndexOf('.') + 1)..]))
                    {
                        viewIssues.Add($"{location} declares local {name}.");
                    }
                }
                else if (ns == XamlNamespace && name == "String")
                {
                    continue;
                }
                else if (ns != AvaloniaNamespace || !LayoutElements.Contains(name))
                {
                    CheckControl(location, ns == AvaloniaNamespace ? name : $"{ns}.{name}", classes);
                }
                else if (classes.Length > 0)
                {
                    viewIssues.Add($"{location} styles a layout element with {string.Join(", ", classes)}.");
                }

                foreach (XAttribute attribute in element.Attributes())
                {
                    if (attribute.IsNamespaceDeclaration
                        || attribute.Name.NamespaceName is XamlNamespace or DesignNamespace or CompatibilityNamespace
                        || attribute.Name.LocalName.StartsWith("DesignPreview.", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    string member = attribute.Name.LocalName;
                    string property = member[(member.LastIndexOf('.') + 1)..];
                    if (property != "Classes" && (OverrideMembers.Contains(property) || IsColorRole(property)))
                    {
                        viewIssues.Add($"{location} sets local {member}.");
                    }

                    if (property is "NavigateUri" or "LaunchUri")
                    {
                        platformIssues.Add($"{location} sets desktop navigation through {member}.");
                    }
                }
            }
        }

        void CheckCode(string path, string text)
        {
            SyntaxTree syntax = CSharpSyntaxTree.ParseText(text, path: path);
            SyntaxNode root = syntax.GetRoot();
            if (syntax.GetDiagnostics().Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
            {
                viewIssues.Add($"{path} has C# syntax the composition check cannot resolve.");
                platformIssues.Add($"{path} has C# syntax the composition check cannot resolve.");
                return;
            }

            UsingDirectiveSyntax[] imports = [.. root.DescendantNodes().OfType<UsingDirectiveSyntax>()];
            ILookup<string, string> aliases = imports.Where(import => import.Alias is not null)
                .ToLookup(import => import.Alias!.Name.Identifier.ValueText, import => import.NamespaceOrType.ToString(), StringComparer.Ordinal);
            foreach (UsingDirectiveSyntax import in imports)
            {
                if (import.Alias is null && IsPlatformNamespace(import.NamespaceOrType.ToString()))
                {
                    platformIssues.Add($"{path} imports {import.NamespaceOrType}.");
                }
            }

            foreach (DirectiveTriviaSyntax directive in root.DescendantTrivia(descendIntoTrivia: true)
                         .Select(trivia => trivia.GetStructure()).OfType<DirectiveTriviaSyntax>())
            {
                if (PlatformDirective().IsMatch(directive.ToString()))
                {
                    platformIssues.Add($"{path} has the platform directive {directive.ToString().Trim()}.");
                }
            }

            foreach (IdentifierNameSyntax identifier in root.DescendantNodes().OfType<IdentifierNameSyntax>())
            {
                string name = identifier.Identifier.ValueText;
                bool usesPlatformNamespace = name == "Platform"
                    && identifier.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null
                    && identifier.Parent is QualifiedNameSyntax or MemberAccessExpressionSyntax
                    && identifier.Parent.ToString() is "GitExtensions.Platform" or "global::GitExtensions.Platform";
                bool activatesWindow = name == "Activate" && identifier.Parent switch
                {
                    InvocationExpressionSyntax invocation => invocation.ArgumentList.Arguments.Count == 0,
                    MemberAccessExpressionSyntax or MemberBindingExpressionSyntax =>
                        identifier.Parent.Parent is InvocationExpressionSyntax invocation && invocation.ArgumentList.Arguments.Count == 0,
                    _ => false,
                };
                if (usesPlatformNamespace || activatesWindow || NativeMembers.Contains(name)
                    || (NativeTypes.Contains(name)
                        && (identifier.Parent is QualifiedNameSyntax or ObjectCreationExpressionSyntax
                            || (identifier.Parent is MemberAccessExpressionSyntax access
                                && (ReferenceEquals(access.Expression, identifier)
                                    || access.Expression.ToString().StartsWith("System.", StringComparison.Ordinal))))))
                {
                    platformIssues.Add($"{path} uses the platform or file-system API {name}.");
                    if (identifier.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null)
                    {
                        sites.Add(PlatformSite.From(identifier));
                    }
                }

                bool changesStyleClasses = name == "Classes" && identifier.Parent switch
                {
                    MemberAccessExpressionSyntax direct when direct.Expression == identifier =>
                        direct.Name.Identifier.ValueText is "Add" or "Clear" or "Remove" or "Set" or "Toggle",
                    MemberAccessExpressionSyntax nested when nested.Parent is MemberAccessExpressionSyntax member =>
                        member.Name.Identifier.ValueText is "Add" or "Clear" or "Remove" or "Set" or "Toggle",
                    AssignmentExpressionSyntax => true,
                    _ => false,
                };
                if (name == "Children" && identifier.Parent is MemberAccessExpressionSyntax children
                    && (children.Expression == identifier || children.Name == identifier)
                    && children.Parent is MemberAccessExpressionSyntax childOperation
                    && childOperation.Name.Identifier.ValueText is "Add" or "Insert" or "SetItems")
                {
                    viewIssues.Add($"{path} constructs part of the control tree in code.");
                }

                if (name == "CustomControl" && identifier.Parent is MemberAccessExpressionSyntax customControl && customControl.Name == identifier)
                {
                    viewIssues.Add($"{path} can use the setting's caller-supplied control, whose presentation and states require direct evidence.");
                }

                string styledMember = name.EndsWith("Property", StringComparison.Ordinal) ? name[..^8] : name;
                if (changesStyleClasses || OverrideMembers.Contains(styledMember) || IsColorRole(styledMember)
                    || name is "AppColor" or "Brushes" or "Colors" or "KnownColor" or "ResourceDictionary" or "StyleInclude" or "SystemColors")
                {
                    viewIssues.Add($"{path} uses {name} in local presentation code.");
                }
            }

            foreach (ObjectCreationExpressionSyntax creation in root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>())
            {
                CheckCodeControl(creation.Type.ToString());
            }

            foreach (VariableDeclarationSyntax declaration in root.DescendantNodes().OfType<VariableDeclarationSyntax>()
                         .Where(declaration => declaration.Variables.Any(variable =>
                             variable.Initializer?.Value is ImplicitObjectCreationExpressionSyntax)))
            {
                CheckCodeControl(declaration.Type.ToString());
            }

            foreach (BaseTypeSyntax baseType in root.DescendantNodes().OfType<BaseTypeSyntax>())
            {
                CheckCodeControl(baseType.Type.ToString());
            }

            foreach (PropertyDeclarationSyntax property in root.DescendantNodes().OfType<PropertyDeclarationSyntax>()
                         .Where(property => property.Modifiers.Any(SyntaxKind.OverrideKeyword) && OverrideMembers.Contains(property.Identifier.ValueText)))
            {
                viewIssues.Add($"{path} overrides {property.Identifier.ValueText}.");
            }

            foreach (MethodDeclarationSyntax method in root.DescendantNodes().OfType<MethodDeclarationSyntax>()
                         .Where(method => method.Modifiers.Any(SyntaxKind.OverrideKeyword)))
            {
                string name = method.Identifier.ValueText;
                if (name is "Render" or "OnGotFocus" or "OnLostFocus"
                    || name.StartsWith("OnPointer", StringComparison.Ordinal) || name.StartsWith("OnKey", StringComparison.Ordinal))
                {
                    viewIssues.Add($"{path} overrides {name}.");
                }
            }

            return;

            void CheckCodeControl(string type)
            {
                foreach (string actual in aliases[type].DefaultIfEmpty(type))
                {
                    string name = actual[(actual.LastIndexOf('.') + 1)..];
                    if (!LayoutElements.Contains(name) && (controls.ContainsKey(name) || mappedViews.Contains(name) || ControlType().IsMatch(name)))
                    {
                        CheckControl(path, name, []);
                    }
                }
            }
        }
    }

    private static bool IsPlatformNamespace(string name) =>
        name is "System.IO" or "System.Runtime.InteropServices" or "Microsoft.Win32" or "GitExtensions.Platform"
        || name.StartsWith("System.IO.", StringComparison.Ordinal)
        || name.StartsWith("System.Runtime.InteropServices.", StringComparison.Ordinal)
        || name.StartsWith("Microsoft.Win32.", StringComparison.Ordinal)
        || name.StartsWith("GitExtensions.Platform.", StringComparison.Ordinal)
        || name.StartsWith("Testably.Abstractions", StringComparison.Ordinal)
        || name.StartsWith("TestableIO.System.IO", StringComparison.Ordinal);

    private static bool IsColorRole(string name) =>
        name.EndsWith("Brush", StringComparison.Ordinal) || name.EndsWith("Color", StringComparison.Ordinal);

    [GeneratedRegex(@"^#(?:if|elif)\b.*\b(?:WINDOWS|LINUX|UNIX|OSX|MACOS|FLATPAK|WIN32|NET\w*_WINDOWS)\b", RegexOptions.CultureInvariant)]
    private static partial Regex PlatformDirective();

    [GeneratedRegex(@"(?:Button|CheckBox|ComboBox|Control|DataGrid|Dialog|Editor|Form|Label|ListBox|Menu|MenuItem|Picker|TextBox|TreeView|Window)$", RegexOptions.CultureInvariant)]
    private static partial Regex ControlType();
}

// parity-scaffolding: Carries the parity composition assessment.
internal sealed record CompositionControl(string Family, IReadOnlyList<string> StyleClasses);

// parity-scaffolding: Carries the parity composition assessment.
internal sealed record CompositionDecision(
    IReadOnlyList<string> Families,
    IReadOnlyList<string> ViewIssues,
    IReadOnlyList<string> PlatformIssues,
    IReadOnlyList<PlatformSite> PlatformSites);

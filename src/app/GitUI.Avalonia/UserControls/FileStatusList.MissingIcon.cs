using Avalonia.Controls;

namespace GitUI;

partial class FileStatusList
{
    private sealed class MissingIcon(string exampleFileName, List<Image> nodes)
    {
        public string ExampleFileName { get; } = exampleFileName;

        // Avalonia updates the pending rows through their image presenters.
        public List<Image> Nodes { get; } = nodes;
    }
}

using System.ComponentModel;
using Avalonia.Media;
using GitExtensions.Extensibility.Git;
using GitUI.UserControls;

namespace GitUI.Compat;

internal sealed class DiffTreeNode(
    string text,
    IImage image,
    FileStatusItem? item,
    RelativePath? folderPath,
    DiffTreeNode? parent,
    bool isGroupHeader,
    int? groupIndex) : INotifyPropertyChanged
{
    private bool _isExpanded;

    public string Text { get; } = text;
    public IImage Image { get; } = image;
    public FileStatusItem? Item { get; } = item;
    public RelativePath? FolderPath { get; } = folderPath;
    public DiffTreeNode? Parent { get; } = parent;
    public bool IsGroupHeader { get; } = isGroupHeader;
    public bool IsFolder => FolderPath is not null;
    public int? GroupIndex { get; } = groupIndex;
    public List<DiffTreeNode> Children { get; } = [];

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value)
            {
                return;
            }

            _isExpanded = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void ExpandAncestors()
    {
        for (DiffTreeNode? parent = Parent; parent is not null; parent = parent.Parent)
        {
            parent.IsExpanded = true;
        }
    }
}

internal sealed class FileTreeNode(string name, string fullPath, FileStatusItem? item, FileTreeNode? parent) : INotifyPropertyChanged
{
    private bool _isExpanded;

    public string Name { get; } = name;
    public string FullPath { get; } = fullPath;
    public FileStatusItem? Item { get; } = item;
    public FileTreeNode? Parent { get; } = parent;
    public bool IsFolder => Item is null;
    public List<FileTreeNode> Children { get; } = [];

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value)
            {
                return;
            }

            _isExpanded = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void ExpandAncestors()
    {
        for (FileTreeNode? parent = Parent; parent is not null; parent = parent.Parent)
        {
            parent.IsExpanded = true;
        }
    }
}

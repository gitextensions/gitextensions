using Avalonia;
using Avalonia.Controls;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs.BrowseDialog.DashboardControl;

public partial class FormDashboardCategoryTitle : GitExtensionsForm
{
    private readonly TranslationString _categoryNameRequiredText = new("Category name is required");
    private readonly TranslationString _categoryNameExistsText = new("Category name already exists");
    private readonly TranslationString _renameCategoryText = new("Rename category");
    private readonly List<string> _existingCategories = [];

    // The native validation message can dispatch another attempt before the user dismisses it.
    private bool _validatingCategory;

    public FormDashboardCategoryTitle()
    {
        InitializeComponent();
        btnOk.Click += OkButton_Click;
        btnCancel.Click += btnCancel_Click;

        // Avalonia queues TextChanged, so use the text property to update the default button immediately.
        txtCategoryName.PropertyChanged += txtCategoryName_TextChanged;
        InitializeComplete();
    }

    public FormDashboardCategoryTitle(IEnumerable<string> existingCategories, string? originalName = null)
        : this()
    {
        if (existingCategories is not null)
        {
            _existingCategories.AddRange(existingCategories);
        }

        if (originalName is not null)
        {
            Category = originalName;
            txtCategoryName.Text = originalName;
            txtCategoryName.SelectAll();
            btnOk.IsEnabled = false;
            Text = _renameCategoryText.Text;
        }
    }

    /// <summary>
    /// Gets the new category.
    /// </summary>
    public string? Category { get; private set; }

    private void OkButton_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        string? name = txtCategoryName.Text;
        if (_validatingCategory || (Category is not null && name == Category))
        {
            return;
        }

        _validatingCategory = true;
        try
        {
            if (string.IsNullOrEmpty(name))
            {
                MessageBoxes.Show(this, _categoryNameRequiredText.Text, lblCategoryName.Text ?? string.Empty, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
                return;
            }

            if (_existingCategories.Contains(name, StringComparer.Ordinal))
            {
                MessageBoxes.Show(this, _categoryNameExistsText.Text, lblCategoryName.Text ?? string.Empty, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
                return;
            }

            Category = name;
            DialogResult = WinFormsShims.DialogResult.OK;
        }
        finally
        {
            _validatingCategory = false;
        }
    }

    private void btnCancel_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        DialogResult = WinFormsShims.DialogResult.Cancel;
    }

    private void txtCategoryName_TextChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TextBox.TextProperty)
        {
            btnOk.IsEnabled = txtCategoryName.Text != Category;
        }
    }
}

using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Threading;
using GitCommands;
using GitExtensions.Extensibility.Git;
using Microsoft;
using ResourceManager;

namespace GitUI.CommandsDialogs.CommitDialog;

public sealed partial class FormCommitTemplateSettings : GitExtensionsDialog
{
    // Avalonia keeps the tooltip caption on the checkbox and has no AutoPopDelay property.
#pragma warning disable SX1309 // Preserve the original Designer field name.
    private readonly DispatcherTimer toolTipRegex = new() { Interval = TimeSpan.FromMilliseconds(20000) };
#pragma warning restore SX1309

    private readonly TranslationString _emptyTemplate =
        new("empty");

    private CommitTemplateItem[]? _commitTemplates;

    private const int _maxCommitTemplates = 10;
    private const int _maxShownCharsForName = 50;
    private const int _maxUsedCharsForName = 80;

    // The WinForms ComboBox mutated its Items collection directly; Avalonia binds an observable list.
    private readonly ObservableCollection<string> _commitTemplateNames = [];

    // Avalonia raises editor change events while a newly selected template is being loaded.
    private bool _loadingSelectedTemplate;

    // parity-scaffolding: Avalonia's view inventory and designer require a parameterless constructor.
    public FormCommitTemplateSettings()
    {
        InitializeComponent();
        InitializeToolTipRegex();
        InitializeComplete();
    }

    public FormCommitTemplateSettings(IGitUICommands commands)
        : base(commands, enablePositionRestore: false)
    {
        InitializeComponent();
        InitializeToolTipRegex();
        buttonOk.Click += buttonOk_Click;
        buttonCancel.Click += buttonCancel_Click;
        _NO_TRANSLATE_comboBoxCommitTemplates.ItemsSource = _commitTemplateNames;
        _NO_TRANSLATE_comboBoxCommitTemplates.SelectionChanged += comboBoxCommitTemplates_SelectedIndexChanged;
        _NO_TRANSLATE_textCommitTemplateText.TextChanged += textCommitTemplateText_TextChanged;
        _NO_TRANSLATE_textBoxCommitTemplateName.TextChanged += textBoxCommitTemplateName_TextChanged;
        checkBoxRegexEnabled.IsCheckedChanged += checkBoxRegexEnabled_CheckedChanged;
        AcceptButton = buttonOk;
        InitializeComplete();

        _NO_TRANSLATE_textBoxCommitTemplateName.MaxLength = _maxUsedCharsForName;

        LoadSettings();
    }

    private void LoadSettings()
    {
        _NO_TRANSLATE_numericMaxFirstLineLength.Value = AppSettings.CommitValidationMaxCntCharsFirstLine;
        _NO_TRANSLATE_numericMaxLineLength.Value = AppSettings.CommitValidationMaxCntCharsPerLine;
        checkBoxSecondLineEmpty.IsChecked = AppSettings.CommitValidationSecondLineMustBeEmpty;
        checkBoxUseIndent.IsChecked = AppSettings.CommitValidationIndentAfterFirstLine;
        _NO_TRANSLATE_textBoxCommitValidationRegex.Text = AppSettings.CommitValidationRegEx;

        _commitTemplates = CommitTemplateItem.LoadFromSettings();

        if (_commitTemplates is null)
        {
            _commitTemplates = new CommitTemplateItem[_maxCommitTemplates];
            for (int i = 0; i < _commitTemplates.Length; i++)
            {
                _commitTemplates[i] = new CommitTemplateItem();
            }
        }
        else if (_commitTemplates.Length < _maxCommitTemplates)
        {
            // Migration: keep the one configured and complete with empty ones
            CommitTemplateItem[] previousCommitTemplates = _commitTemplates;
            _commitTemplates = new CommitTemplateItem[_maxCommitTemplates];
            for (int i = 0; i < _commitTemplates.Length; i++)
            {
                _commitTemplates[i] = i < previousCommitTemplates.Length ? previousCommitTemplates[i] : new CommitTemplateItem();
            }
        }

        _commitTemplateNames.Clear();

        for (int i = 0; i < _commitTemplates.Length; i++)
        {
            _commitTemplateNames.Add(string.Empty);
            RefreshLineInListBox(i);
        }

        _NO_TRANSLATE_comboBoxCommitTemplates.SelectedIndex = 0;
        checkBoxAutoWrap.IsChecked = AppSettings.CommitValidationAutoWrap;
    }

    private void SaveSettings()
    {
        AppSettings.CommitValidationMaxCntCharsFirstLine.Value = Convert.ToInt32(_NO_TRANSLATE_numericMaxFirstLineLength.Value ?? 0);
        AppSettings.CommitValidationMaxCntCharsPerLine.Value = Convert.ToInt32(_NO_TRANSLATE_numericMaxLineLength.Value ?? 0);
        AppSettings.CommitValidationSecondLineMustBeEmpty.Value = checkBoxSecondLineEmpty.IsChecked == true;
        AppSettings.CommitValidationIndentAfterFirstLine.Value = checkBoxUseIndent.IsChecked == true;
        AppSettings.CommitValidationRegEx.Value = _NO_TRANSLATE_textBoxCommitValidationRegex.Text ?? string.Empty;

        CommitTemplateItem.SaveToSettings(_commitTemplates);
        AppSettings.CommitValidationAutoWrap.Value = checkBoxAutoWrap.IsChecked == true;
    }

    private void buttonOk_Click(object? sender, EventArgs e)
    {
        SaveSettings();
        Close();
    }

    private void buttonCancel_Click(object? sender, EventArgs e)
    {
        Close();
    }

    private void textCommitTemplateText_TextChanged(object? sender, EventArgs e)
    {
        Validates.NotNull(_commitTemplates);
        if (_loadingSelectedTemplate || _NO_TRANSLATE_comboBoxCommitTemplates.SelectedIndex < 0)
        {
            return;
        }

        string text = _NO_TRANSLATE_textCommitTemplateText.Text ?? string.Empty;
        CommitTemplateItem template = _commitTemplates[_NO_TRANSLATE_comboBoxCommitTemplates.SelectedIndex];
        if (template.Text == text)
        {
            return;
        }

        template.Text = text;
    }

    private void textBoxCommitTemplateName_TextChanged(object? sender, EventArgs e)
    {
        Validates.NotNull(_commitTemplates);
        if (_loadingSelectedTemplate || _NO_TRANSLATE_comboBoxCommitTemplates.SelectedIndex < 0)
        {
            return;
        }

        string name = _NO_TRANSLATE_textBoxCommitTemplateName.Text ?? string.Empty;
        CommitTemplateItem template = _commitTemplates[_NO_TRANSLATE_comboBoxCommitTemplates.SelectedIndex];
        if (template.Name == name)
        {
            return;
        }

        template.Name = name;
        RefreshLineInListBox(_NO_TRANSLATE_comboBoxCommitTemplates.SelectedIndex);
    }

    private void comboBoxCommitTemplates_SelectedIndexChanged(object? sender, EventArgs e)
    {
        Validates.NotNull(_commitTemplates);

        // Avalonia raises SelectionChanged with -1 while the item list is (re)assigned.
        if (_NO_TRANSLATE_comboBoxCommitTemplates.SelectedIndex < 0)
        {
            return;
        }

        _loadingSelectedTemplate = true;
        try
        {
            _NO_TRANSLATE_textCommitTemplateText.Text = _commitTemplates[_NO_TRANSLATE_comboBoxCommitTemplates.SelectedIndex].Text;
            _NO_TRANSLATE_textBoxCommitTemplateName.Text = _commitTemplates[_NO_TRANSLATE_comboBoxCommitTemplates.SelectedIndex].Name;
            checkBoxRegexEnabled.IsChecked = _commitTemplates[_NO_TRANSLATE_comboBoxCommitTemplates.SelectedIndex].IsRegex;
        }
        finally
        {
            _loadingSelectedTemplate = false;
        }
    }

    private void RefreshLineInListBox(int line)
    {
        Validates.NotNull(_commitTemplates);

        string comboBoxText;

        if (!string.IsNullOrEmpty(_commitTemplates[line].Name))
        {
            comboBoxText = _commitTemplates[line].Name.ShortenTo(_maxShownCharsForName);
        }
        else
        {
            comboBoxText = "<" + _emptyTemplate.Text + ">";
        }

        bool restoreSelection = _NO_TRANSLATE_comboBoxCommitTemplates.SelectedIndex == line;
        _commitTemplateNames[line] = $"{line + 1} : {comboBoxText}";
        if (restoreSelection && _NO_TRANSLATE_comboBoxCommitTemplates.SelectedIndex != line)
        {
            // Replacing an Avalonia ItemsSource entry clears its selected item.
            _NO_TRANSLATE_comboBoxCommitTemplates.SelectedIndex = line;
        }
    }

    private void checkBoxRegexEnabled_CheckedChanged(object? sender, EventArgs e)
    {
        if (_loadingSelectedTemplate || _NO_TRANSLATE_comboBoxCommitTemplates.SelectedIndex < 0)
        {
            return;
        }

        bool isRegex = checkBoxRegexEnabled.IsChecked == true;
        CommitTemplateItem template = _commitTemplates![_NO_TRANSLATE_comboBoxCommitTemplates.SelectedIndex];
        if (template.IsRegex == isRegex)
        {
            return;
        }

        template.IsRegex = isRegex;
    }

    private void InitializeToolTipRegex()
    {
        toolTipRegex.Tick += (_, _) =>
        {
            toolTipRegex.Stop();
            ToolTip.SetIsOpen(checkBoxRegexEnabled, false);
        };
        checkBoxRegexEnabled.PropertyChanged += (_, e) =>
        {
            if (e.Property == ToolTip.IsOpenProperty)
            {
                toolTipRegex.IsEnabled = ToolTip.GetIsOpen(checkBoxRegexEnabled);
            }
        };
        checkBoxRegexEnabled.DetachedFromVisualTree += (_, _) => toolTipRegex.Stop();
    }
}

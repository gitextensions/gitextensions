using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using GitExtensions.Extensibility.Git;
using GitUI.CommandsDialogs;
using GitUI.Editor;
using GitUI.HelperDialogs;

namespace GitExtensionsTests;

// parity-scaffolding: Seeds the exact preview rows and inspects the real Verify controls.
internal static class FormVerifyTestSupport
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly Type _formType = typeof(FormVerify);
    private static readonly Type _lostObjectType = _formType.GetNestedType("LostObject", BindingFlags.NonPublic)!;
    private static readonly Type _objectKind = _formType.GetNestedType("LostObjectType", BindingFlags.NonPublic)!;

    public static Accessor GetTestAccessor(this FormVerify form) => new(form);

    internal readonly struct Accessor(FormVerify form)
    {
        public Button Close => form.FindControl<Button>("btnCloseDialog")!;

        public CheckBox FullCheck => form.FindControl<CheckBox>("FullCheck")!;

        public CheckBox NoReflogs => form.FindControl<CheckBox>("NoReflogs")!;

        public CheckBox ShowCommits => form.FindControl<CheckBox>("ShowCommitsAndTags")!;

        public CheckBox ShowOther => form.FindControl<CheckBox>("ShowOtherObjects")!;

        public CheckBox Unreachable => form.FindControl<CheckBox>("Unreachable")!;

        public ListBox Warnings => form.FindControl<ListBox>("Warnings")!;

        public MenuItem CreateBranch => Warnings.ContextMenu!.Items.OfType<MenuItem>().Single(item => item.Name == "mnuLostObjectsCreateBranch");

        public MenuItem CreateTag => Warnings.ContextMenu!.Items.OfType<MenuItem>().Single(item => item.Name == "mnuLostObjectsCreateTag");

        public MenuItem SaveAs => Warnings.ContextMenu!.Items.OfType<MenuItem>().Single(item => item.Name == "saveAsToolStripMenuItem");

        public IReadOnlyList<string> RawTypes => [.. Warnings.Items.Cast<object>().Select(item => GetLostObjectProperty<string>(item, "RawType"))];

        public string Options => GetOptions(form);

        public int SelectedCount => GetSelectedObjectIds(form).Count;

        public static IReadOnlyList<(string RawType, string ObjectId, string? Subject)> Parse(IGitModule module, string output)
        {
            MethodInfo parseMethod = _formType.GetMethod("ParseLostObjects", BindingFlags.Static | BindingFlags.NonPublic)!;
            IEnumerable rows = (IEnumerable)parseMethod.Invoke(null, [module, output])!;
            return [.. rows.Cast<object>().Select(item => (
                GetLostObjectProperty<string>(item, "RawType"),
                GetLostObjectProperty<ObjectId>(item, "ObjectId").ToString(),
                GetLostObjectProperty<string?>(item, "Subject")))];
        }

        public void SelectAll(bool selected) => form.FindControl<CheckBox>("columnIsLostObjectSelected")!.IsChecked = selected;

        public FormEdit? CreateCurrentItemView() => CreateView(form);

        public void SetPreviewRows()
        {
            IList lostObjects = (IList)_formType.GetField("_lostObjects", PrivateInstance)!.GetValue(form)!;
            lostObjects.Clear();
            lostObjects.Add(CreatePreviewRow("Commit", "dangling commit", "1111111111111111111111111111111111111111",
                new DateTime(2026, 7, 21, 10, 30, 0), "Recover the lost feature work", "Ada Developer",
                ObjectId.Parse("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")));
            lostObjects.Add(CreatePreviewRow("Commit", "unreachable commit", "2222222222222222222222222222222222222222",
                new DateTime(2026, 7, 19, 9, 15, 0), "Temporary experiment", "Grace Contributor"));
            lostObjects.Add(CreatePreviewRow("Blob", "dangling blob (seemingly: cs)", "3333333333333333333333333333333333333333",
                new DateTime(2026, 7, 18, 8, 0, 0), null, null));
            SortColumn(form) = "Date";
            SortAscending(form) = false;
            UpdateFilteredLostObjects(form);
            form.FindControl<FileViewer>("fileViewer")!.ViewFixedPatch(
                "commit.patch",
                "commit 1111111111111111111111111111111111111111\nAuthor: Ada Developer\n\n    Recover the lost feature work\n\ndiff --git a/recovered.cs b/recovered.cs\n--- a/recovered.cs\n+++ b/recovered.cs\n@@ -1 +1 @@\n-old content\n+recovered content\n");
        }

        public void SortByType()
        {
            SortColumn(form) = "RawType";
            SortAscending(form) = true;
            UpdateFilteredLostObjects(form);
        }
    }

    private static T GetLostObjectProperty<T>(object row, string name) => (T)_lostObjectType.GetProperty(name)!.GetValue(row)!;

    private static object CreatePreviewRow(string kind, string rawType, string objectId, DateTime date, string? subject, string? author, ObjectId parent = default)
    {
        object item = Activator.CreateInstance(_lostObjectType, PrivateInstance, null,
            [Enum.Parse(_objectKind, kind), rawType, ObjectId.Parse(objectId)], null)!;
        _lostObjectType.GetProperty("Date")!.SetValue(item, date);
        _lostObjectType.GetProperty("Subject")!.SetValue(item, subject);
        _lostObjectType.GetProperty("Author")!.SetValue(item, author);
        _lostObjectType.GetProperty("Parent")!.SetValue(item, parent);
        return item;
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetOptions")]
    private static extern string GetOptions(FormVerify form);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_selectedObjectIds")]
    private static extern ref readonly HashSet<ObjectId> GetSelectedObjectIds(FormVerify form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CreateCurrentItemView")]
    private static extern FormEdit? CreateView(FormVerify form);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_sortColumn")]
    private static extern ref string? SortColumn(FormVerify form);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_sortAscending")]
    private static extern ref bool SortAscending(FormVerify form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "UpdateFilteredLostObjects")]
    private static extern void UpdateFilteredLostObjects(FormVerify form);
}

using GitUI;

namespace GitExtensionsTests;

internal sealed class InitializedTestForm : GitExtensionsForm
{
    public InitializedTestForm()
    {
        InitializeComplete();
    }
}

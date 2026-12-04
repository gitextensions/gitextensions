using System.Globalization;
using GitCommands;
using GitUI;
using GitUI.UserControls.RevisionGrid.Columns;

namespace GitUITests.UserControls.RevisionGrid;

[SetCulture("en-US")]
[SetUICulture("en-US")]
[NonParallelizable]
public class DateColumnProviderTests
{
    private bool _originalRelativeDate;
    private bool _originalOmitSeconds;

    [SetUp]
    public void SetUp()
    {
        _originalRelativeDate = AppSettings.RelativeDate.Value;
        _originalOmitSeconds = AppSettings.OmitSecondsInRevisionGridDate.Value;
        AppSettings.RelativeDate.Value = false;
        AppSettings.OmitSecondsInRevisionGridDate.Value = false;
    }

    [TearDown]
    public void TearDown()
    {
        AppSettings.RelativeDate.Value = _originalRelativeDate;
        AppSettings.OmitSecondsInRevisionGridDate.Value = _originalOmitSeconds;
    }

    private static readonly CultureInfo _enUs = CultureInfo.GetCultureInfo("en-US");
    private static readonly CultureInfo _deDe = CultureInfo.GetCultureInfo("de-DE");

    [TestCase("en-US")]
    [TestCase("de-DE")]
    public void FormatDate_should_show_seconds_when_setting_is_off(string cultureName)
    {
        CultureInfo culture = CultureInfo.GetCultureInfo(cultureName);
        DateTime dt = new(2024, 5, 17, 14, 3, 42);

        // "G" is the culture-aware format used before the seconds-omission feature
        DateColumnProvider.GetTestAccessor().FormatDate(dt, culture).Should().Be(dt.ToString("G", culture));
        DateColumnProvider.GetTestAccessor().FormatDate(dt, culture).Should().Contain("42");
    }

    [Test]
    public void FormatDate_should_omit_seconds_using_culture_short_time_when_setting_is_on()
    {
        AppSettings.OmitSecondsInRevisionGridDate.Value = true;
        DateTime dt = new(2024, 5, 17, 14, 3, 42);

        DateColumnProvider.GetTestAccessor().FormatDate(dt, _enUs).Should().Be(dt.ToString("g", _enUs));
        DateColumnProvider.GetTestAccessor().FormatDate(dt, _enUs).Should().Be("5/17/2024 2:03 PM");
        DateColumnProvider.GetTestAccessor().FormatDate(dt, _deDe).Should().Be(dt.ToString("g", _deDe));
        DateColumnProvider.GetTestAccessor().FormatDate(dt, _deDe).Should().NotContain("42");
    }

    [Test]
    public void FormatDate_should_return_empty_for_min_value()
    {
        DateColumnProvider.GetTestAccessor().FormatDate(DateTime.MinValue).Should().BeEmpty();
    }

    [Test]
    public void FormatDate_should_return_empty_for_max_value()
    {
        DateColumnProvider.GetTestAccessor().FormatDate(DateTime.MaxValue).Should().BeEmpty();
    }
}

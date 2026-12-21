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
        DateTime dt = new(2024, 5, 17, 14, 3, 42, DateTimeKind.Local);

        // "G" is the culture-aware format used before the seconds-omission feature
        DateColumnProvider.GetTestAccessor().FormatDate(dt, culture).Should().Be(dt.ToString("G", culture));
        DateColumnProvider.GetTestAccessor().FormatDate(dt, culture).Should().Contain("42");
    }

    [Test]
    public void FormatDate_should_omit_seconds_using_culture_short_time_when_setting_is_on()
    {
        AppSettings.OmitSecondsInRevisionGridDate.Value = true;
        DateTime dt = new(2024, 5, 17, 14, 3, 42, DateTimeKind.Local);

        DateColumnProvider.GetTestAccessor().FormatDate(dt, _enUs).Should().Be(dt.ToString("g", _enUs));
        DateColumnProvider.GetTestAccessor().FormatDate(dt, _deDe).Should().Be(dt.ToString("g", _deDe));
        DateColumnProvider.GetTestAccessor().FormatDate(dt, _deDe).Should().NotContain("42");
    }

    [TestCase("HH:mm:ss", "17.05.2024 14:03")]
    [TestCase("h:mm:ss tt", "17.05.2024 2:03 PM")]
    [TestCase("HH.mm.ss", "17.05.2024 14.03")]
    [TestCase("HH-mm-ss", "17.05.2024 14-03")]
    [TestCase("HH - mm - ss", "17.05.2024 14 - 03")]
    [TestCase("HH:mm 's'", "17.05.2024 14:03 s")]
    [TestCase("HH:mm:ss 'Uhr'", "17.05.2024 14:03 Uhr")]
    [TestCase(@"HH:mm \s", "17.05.2024 14:03 s")]
    public void FormatDate_should_strip_seconds_from_customised_short_time_pattern(string shortTimePattern, string expected)
    {
        AppSettings.OmitSecondsInRevisionGridDate.Value = true;
        CultureInfo culture = (CultureInfo)CultureInfo.GetCultureInfo("de-DE").Clone();
        culture.DateTimeFormat.ShortTimePattern = shortTimePattern;

        DateColumnProvider.GetTestAccessor().FormatDate(new DateTime(2024, 5, 17, 14, 3, 42, DateTimeKind.Local), culture).Should().Be(expected);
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

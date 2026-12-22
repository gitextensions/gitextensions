using System.Text;
using BugReporter;
using BugReporter.Serialization;

namespace BugReporterTests;

[TestFixture]
public sealed class ProgramTests
{
    // The first command-line argument is the path to the executable
    private static readonly string ExecutablePath = typeof(Program).Assembly.Location;

    [Test]
    public void DecodePayload_should_return_the_exception_passed_after_the_executable_path()
    {
        string xml = new SerializableException(new Exception("OPPS!")).ToXmlString();
        string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(xml));

        SerializableException? exception = Program.TestAccessor.DecodePayload([ExecutablePath, payload]);

        exception.Should().NotBeNull();
        exception.Message.Should().Be("OPPS!");
    }

    [Test]
    public void DecodePayload_should_not_treat_the_executable_path_as_payload()
    {
        // Regression test for https://github.com/gitextensions/gitextensions/issues/13505
        Program.TestAccessor.DecodePayload([ExecutablePath]).Should().BeNull();
    }

    [Test]
    public void DecodePayload_should_report_a_payload_that_is_not_base64()
    {
        SerializableException? exception = Program.TestAccessor.DecodePayload([ExecutablePath, "not base64!"]);

        exception.Should().NotBeNull();
        exception.Message.Should().StartWith("Failed to decode the error payload");
    }
}

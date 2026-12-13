using StoryForge.App.Security;

namespace StoryForge.Tests;

public sealed class AuthEventLogTests
{
    [Fact]
    public void The_auth_log_rotates_when_it_reaches_the_cap()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "sf-auth-log-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            var log = new AuthEventLog(directory, maxBytes: 200);

            for (var index = 0; index < 5; index++)
            {
                log.Write(
                    "login",
                    "failure",
                    "owner",
                    remoteAddress: "127.0.0.1",
                    detail: new string('x', 80));
            }

            Assert.True(File.Exists(Path.Combine(directory, "auth.log.1")));
            Assert.True(new FileInfo(Path.Combine(directory, "auth.log")).Length <= 400);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

using RapooControl.Services;

namespace RapooControl.Tests;

/// <summary>Points every app path (and so app.log) at a scratch folder, so tests never touch the real profile.</summary>
[SetUpFixture]
public sealed class TestEnvironment
{
    private string _root = "";

    [OneTimeSetUp]
    public void SetUp()
    {
        _root = Directory.CreateTempSubdirectory("rapoo-tests").FullName;
        Environment.SetEnvironmentVariable("RAPOO_DATA_DIR", _root);
    }

    [OneTimeTearDown]
    public void TearDown()
    {
        Environment.SetEnvironmentVariable("RAPOO_DATA_DIR", null);
        Directory.Delete(_root, recursive: true);
    }
}

public sealed class AppLogTests
{
    [Test]
    public void SurvivedFailuresLeaveATrace()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(AppLog.FilePath)!);
        File.Delete(AppLog.FilePath);
        AppLog.Warn("read prefs", new IOException("disk gone"));
        AppLog.Error("device thread", new InvalidOperationException("bug"));
        var text = File.ReadAllText(AppLog.FilePath);
        Assert.That(text, Does.Contain("WARN  read prefs: IOException: disk gone"));
        Assert.That(text, Does.Contain("ERROR device thread: System.InvalidOperationException: bug"));
    }

    [Test]
    public void ARepeatedFailureIsWrittenOnce()
    {
        for (var i = 0; i < 100; i++)
        {
            AppLog.Warn("probe", new IOException("same every five seconds", new InvalidOperationException("root cause")));
        }
        var lines = File.ReadAllLines(AppLog.FilePath).Where(line => line.Contains("same every five seconds", StringComparison.Ordinal)).ToArray();
        Assert.That(lines, Has.Length.EqualTo(1));
        Assert.That(lines[0], Does.EndWith("<- InvalidOperationException: root cause"));
    }

    [Test]
    public void TheLogRotatesInsteadOfGrowing()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(AppLog.FilePath)!);
        File.WriteAllText(AppLog.FilePath, new string('x', 300 * 1024));
        AppLog.Warn("after rotation", new IOException("x"));
        Assert.That(new FileInfo(AppLog.FilePath).Length, Is.LessThan(1024));
        Assert.That(File.Exists(AppLog.FilePath + ".1"), Is.True);
    }
}

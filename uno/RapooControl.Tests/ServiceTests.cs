using System.Net.Sockets;
using RapooControl.Device;
using RapooControl.Localization;
using RapooControl.Services;
using RapooControl.ViewModels;
using RapooControl.Views;

namespace RapooControl.Tests;

[TestFixture]
public sealed class DesktopPreferencesTests
{
    private string _dir = string.Empty;

    [SetUp]
    public void SetUp() => _dir = Directory.CreateTempSubdirectory("rapoo-prefs").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_dir, recursive: true);

    [Test]
    public void AChangeSurvivesARestart()
    {
        var first = new DesktopPreferences(Path.Combine(_dir, "new"));
        first.Load();
        Assert.That(first.SetCloseToTray(true), Is.True, "the folder is created on demand");
        var second = new DesktopPreferences(Path.Combine(_dir, "new"));
        second.Load();
        Assert.That(second.CloseToTray, Is.True);
    }

    [Test]
    public void AFailedSaveDoesNotLingerInMemory()
    {
        var blocked = Path.Combine(_dir, "file");
        File.WriteAllText(blocked, "a file where the folder belongs");
        var preferences = new DesktopPreferences(blocked);
        var raised = 0;
        preferences.Changed += (_, _) => raised++;
        Assert.That(preferences.SetCloseToTray(true), Is.False);
        Assert.That((preferences.CloseToTray, raised), Is.EqualTo((false, 1)), "reported as failed, so it must not be in effect");
    }

    [Test]
    public void SmokeDefaultsNeverReachTheDisk()
    {
        var preferences = new DesktopPreferences(_dir);
        preferences.UseSmokeDefaults();
        preferences.Load();
        Assert.That(preferences.SetCloseToTray(true), Is.False);
        Assert.That(Directory.GetFiles(_dir), Is.Empty);
    }
}

[TestFixture]
public sealed class SingleInstanceTests
{
    [Test]
    public void ALaterLaunchShowsTheOwnerEvenAfterABadClient()
    {
        using var owner = new SingleInstance();
        Assert.That(owner.TryAcquire(requestShow: true), Is.True);
        var shown = 0;
        owner.SetShowHandler(() => { Interlocked.Increment(ref shown); return true; });

        var portFile = Path.Combine(AppPaths.DataDirectory, "uno-instance.port");
        var port = int.Parse(File.ReadAllText(portFile).Split(':')[1], System.Globalization.CultureInfo.InvariantCulture);
        using (var rude = new TcpClient("127.0.0.1", port))
        {
            rude.LingerState = new LingerOption(true, 0); // reset instead of a normal close
        }

        using var second = new SingleInstance();
        Assert.That(second.TryAcquire(requestShow: true), Is.False, "the owner answered");
        Assert.That(shown, Is.EqualTo(1));
    }
}

[TestFixture]
public sealed class PageFeedbackTests
{
    [Test]
    public async Task BackingOutIsNotAnError()
    {
        var feedback = new PageFeedback();
        await feedback.RunAsync(() => throw new OperationCanceledException(), StringKey.OfficialSoftwareLaunched);
        Assert.That((feedback.HasMessage, feedback.IsBusy), Is.EqualTo((false, false)), "neither 'launched' nor 'failed'");
    }
}

[TestFixture]
public sealed class MainViewModelTests
{
    [TestCase(0x1211, true)]
    [TestCase(0x4612, false)]
    public async Task FactoryReset_IsOfferedOnlyForVerifiedMice(int productId, bool offered)
    {
        var dir = Directory.CreateTempSubdirectory("rapoo-test").FullName;
        using (var service = new DeviceService(dir, new VirtualMouse((ushort)productId)))
        {
            var shell = new MainViewModel(service);
            for (var i = 0; i < 200 && !shell.CanConfigureDevice; i++)
            {
                await Task.Delay(20);
            }
            Assert.That((shell.CanConfigureDevice, shell.CanFactoryReset), Is.EqualTo((true, offered)));
        }
        Directory.Delete(dir, recursive: true);
    }
}

using RapooControl.Device;
using RapooControl.ViewModels;

namespace RapooControl.Tests;

[TestFixture]
public sealed class DpiPageViewModelTests
{
    [Test]
    public async Task EditingAStage_MarksDirtyAndApplies()
    {
        var dir = Directory.CreateTempSubdirectory("rapoo-test").FullName;
        using var service = new DeviceService(dir, new VirtualMouse());
        var shell = new MainViewModel(service);
        Snapshot? snapshot = null;
        for (var i = 0; i < 100 && snapshot is null; i++)
        {
            await Task.Delay(20);
            snapshot = service.Cached;
        }
        shell.Dpi.Load(snapshot!);
        Assert.Multiple(() =>
        {
            Assert.That(shell.Dpi.StageCount, Is.EqualTo(7));
            Assert.That(shell.Dpi.IsDirty, Is.False);
            Assert.That(shell.Dpi.PollingRateOptions, Does.Contain("4,000 Hz"));
        });

        shell.Dpi.Stages[0].X = 912;
        shell.Dpi.StageCountIndex = 2;
        Assert.That(shell.Dpi.IsDirty, Is.True);
        await shell.Dpi.ApplyAsync();

        Assert.Multiple(() =>
        {
            Assert.That(shell.Dpi.IsDirty, Is.False);
            Assert.That(service.Cached!.Dpi.Stages[0].X, Is.EqualTo(900));
            Assert.That(service.Cached.Dpi.StageCount, Is.EqualTo(3));
            Assert.That(shell.Dpi.Stages[4].IsVisible, Is.False);
        });
        Directory.Delete(dir, recursive: true);
    }

    [Test]
    public void XAndY_AreLinkedUnlessTheMouseAlreadyDiffers()
    {
        var dir = Directory.CreateTempSubdirectory("rapoo-test").FullName;
        using var service = new DeviceService(dir, new VirtualMouse());
        var vm = new MainViewModel(service).Dpi;
        var model = Model.Reference(Link.Wireless);
        DpiStage[] Stages(int y2) => Enumerable.Range(1, DpiConfig.Slots).Select(i => new DpiStage(i, 400 * i, i == 2 ? y2 : 400 * i)).ToArray();
        Snapshot Snap(DpiConfig dpi) => new(1, model, Opcodes.GenA, new Battery(50, false), null, 1000, dpi,
            new SensorConfig(1, false, 3, 3, 10, false, false, 0, false, true), Protocol.DefaultButtons(model));

        vm.Load(Snap(new DpiConfig(3, 1, Stages(800))));
        Assert.That((vm.SeparateXY, vm.IsDirty), Is.EqualTo((false, false)), "equal axes open linked and clean");
        vm.Stages[1].Dpi = 1600;
        Assert.That((vm.Stages[1].X, vm.Stages[1].Y, vm.IsDirty), Is.EqualTo((1600d, 1600d, true)), "one value sets both axes");

        vm.Load(Snap(new DpiConfig(3, 1, Stages(1200))));
        Assert.That((vm.SeparateXY, vm.IsDirty, vm.Stages[1].Y), Is.EqualTo((true, false, 1200d)), "different axes open separated, unchanged");
        vm.SeparateXY = false;
        Assert.That((vm.Stages[1].Y, vm.IsDirty), Is.EqualTo((800d, true)), "linking makes Y follow X");

        var inactive = Stages(800);
        inactive[5] = new DpiStage(6, 2400, 3000); // an inactive slot with different axes stays as it is
        vm.Load(Snap(new DpiConfig(3, 1, inactive)));
        Assert.That((vm.SeparateXY, vm.IsDirty, vm.Stages[5].Y), Is.EqualTo((false, false, 3000d)));
        Directory.Delete(dir, recursive: true);
    }
}

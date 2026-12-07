// RELEASE v1.0 test-gap closures (judge gap analysis t_76e94dde → t_696fca00):
// G3 + G4 — ConfigureViewModel edit surfaces the VM-contract suite under-covered:
//   G3) EffectItemViewModel setters must write back to Config.Effects at the row's
//       index as a DISTINCT (replacement) Effect instance — only the Id-rename
//       write-back was asserted before, so a regression where any other edit stops
//       reaching the engine config would not be caught.
//   G4) DeviceAutoReconnect0/1 must two-way round-trip into Config.Device.
//       AutoReconnectMs[0]/[1] and stay safe when the array is empty or shorter.
using EdMoza.AvaloniaUI.ViewModels;

namespace EdMoza.AvaloniaUI.Tests;

public class EffectItemWriteBackTests
{
    private static EffectItemViewModel FirstItem(ConfigureViewModel vm)
    {
        Assert.NotEmpty(vm.EffectItems);
        return vm.EffectItems[0];
    }

    /// <summary>Core write-back for one setter. The pre-edit record (<paramref name="original"/>)
    /// must be REPLACED in Config.Effects[index] — a distinct instance carrying the edited
    /// value — proving the setter reaches the engine config (a Replace()-style write-back),
    /// not an in-place mutation the engine would never see.</summary>
    private static void AssertWrittenBack(ConfigureViewModel vm, int index, Effect original)
    {
        var updated = vm.Config.Effects[index];
        Assert.NotSame(original, updated);
    }

    [Fact]
    public void Enabled_Setter_Writes_Back_To_Config_Effects()
    {
        var vm = new ConfigureViewModel();
        var item = FirstItem(vm);
        int i = item.Index;
        var original = item.Effect;

        item.Enabled = !original.Enabled;

        Assert.Equal(item.Enabled, vm.Config.Effects[i].Enabled);
        AssertWrittenBack(vm, i, original);
    }

    [Fact]
    public void TypeName_Setter_Writes_Back_To_Config_Effects()
    {
        var vm = new ConfigureViewModel();
        var item = FirstItem(vm);
        int i = item.Index;
        var original = item.Effect;

        item.TypeName = "square";   // different from the shipped default

        Assert.Equal(EffectType.square, vm.Config.Effects[i].Type);
        AssertWrittenBack(vm, i, original);
    }

    [Fact]
    public void Mag_Setter_Writes_Back_To_Config_Effects()
    {
        var vm = new ConfigureViewModel();
        var item = FirstItem(vm);
        int i = item.Index;
        var original = item.Effect;

        item.Mag = 0.42;

        Assert.Equal(0.42, vm.Config.Effects[i].Mag);
        AssertWrittenBack(vm, i, original);
    }

    [Fact]
    public void DurationMs_Setter_Writes_Back_To_Config_Effects()
    {
        var vm = new ConfigureViewModel();
        var item = FirstItem(vm);
        int i = item.Index;
        var original = item.Effect;

        item.DurationMs = 1234;

        Assert.Equal(1234, vm.Config.Effects[i].DurationMs);
        AssertWrittenBack(vm, i, original);
    }

    [Fact]
    public void AxisName_Setter_Writes_Back_To_Config_Effects()
    {
        var vm = new ConfigureViewModel();
        var item = FirstItem(vm);
        int i = item.Index;
        var original = item.Effect;

        item.AxisName = "y";

        Assert.Equal(EffectAxis.y, vm.Config.Effects[i].Axis);
        AssertWrittenBack(vm, i, original);
    }

    [Fact]
    public void DirectionX_Setter_Writes_Back_To_Config_Effects()
    {
        var vm = new ConfigureViewModel();
        var item = FirstItem(vm);
        int i = item.Index;
        var original = item.Effect;

        item.DirectionX = -12;

        Assert.Equal(-12, vm.Config.Effects[i].Direction[0]);
        AssertWrittenBack(vm, i, original);
    }

    [Fact]
    public void DirectionY_Setter_Writes_Back_To_Config_Effects()
    {
        var vm = new ConfigureViewModel();
        var item = FirstItem(vm);
        int i = item.Index;
        var original = item.Effect;

        item.DirectionY = 7;

        Assert.Equal(7, vm.Config.Effects[i].Direction[1]);
        AssertWrittenBack(vm, i, original);
    }

    [Fact]
    public void AttackLevel_Setter_Writes_Back_To_Config_Effects()
    {
        var vm = new ConfigureViewModel();
        var item = FirstItem(vm);
        int i = item.Index;
        var original = item.Effect;

        item.AttackLevel = 0.9;

        Assert.Equal(0.9, vm.Config.Effects[i].Envelope.attackLevel);
        AssertWrittenBack(vm, i, original);
    }

    [Fact]
    public void FadeLevel_Setter_Writes_Back_To_Config_Effects()
    {
        var vm = new ConfigureViewModel();
        var item = FirstItem(vm);
        int i = item.Index;
        var original = item.Effect;

        item.FadeLevel = 0.8;

        Assert.Equal(0.8, vm.Config.Effects[i].Envelope.fadeLevel);
        AssertWrittenBack(vm, i, original);
    }

    [Fact]
    public void AttackMs_Setter_Writes_Back_To_Config_Effects()
    {
        var vm = new ConfigureViewModel();
        var item = FirstItem(vm);
        int i = item.Index;
        var original = item.Effect;

        item.AttackMs = 55;

        Assert.Equal(55, vm.Config.Effects[i].Envelope.attackMs);
        AssertWrittenBack(vm, i, original);
    }

    [Fact]
    public void FadeMs_Setter_Writes_Back_To_Config_Effects()
    {
        var vm = new ConfigureViewModel();
        var item = FirstItem(vm);
        int i = item.Index;
        var original = item.Effect;

        item.FadeMs = 66;

        Assert.Equal(66, vm.Config.Effects[i].Envelope.fadeMs);
        AssertWrittenBack(vm, i, original);
    }

    [Fact]
    public void Edits_Are_Index_Stable_Across_All_Setters()
    {
        // Writing every editable field must land back at the SAME index (the engine
        // config keyed by position), never appended or shifted.
        var vm = new ConfigureViewModel();
        var item = FirstItem(vm);
        int i = item.Index;
        var expected = vm.Config.Effects[i];

        item.Enabled = false;
        item.TypeName = "ramp";
        item.Mag = 0.2;
        item.DurationMs = 300;
        item.AxisName = "both";
        item.DirectionX = 1;
        item.DirectionY = -1;
        item.AttackLevel = 0.1;
        item.FadeLevel = 0.2;
        item.AttackMs = 10;
        item.FadeMs = 20;

        var e = vm.Config.Effects[i];
        Assert.Equal(i, item.Index);
        Assert.NotSame(expected, e);
        Assert.False(e.Enabled);
        Assert.Equal(EffectType.ramp, e.Type);
        Assert.Equal(0.2, e.Mag);
        Assert.Equal(300, e.DurationMs);
        Assert.Equal(EffectAxis.both, e.Axis);
        Assert.Equal(new[] { 1, -1 }, e.Direction);
        Assert.Equal(new EffectEnvelope(0.1, 0.2, 10, 20), e.Envelope);
    }
}

public class DeviceAutoReconnectTests
{
    [Fact]
    public void Defaults_Are_Exposed_For_Two_Way_Editing()
    {
        var vm = new ConfigureViewModel();

        // The shipped default Device.AutoReconnectMs is { 1000, 5000 }.
        Assert.Equal(1000, vm.DeviceAutoReconnect0);
        Assert.Equal(5000, vm.DeviceAutoReconnect1);
    }

    [Fact]
    public void Setter_Round_Trips_Into_The_Int_Array()
    {
        var vm = new ConfigureViewModel();

        vm.DeviceAutoReconnect0 = 1111;
        vm.DeviceAutoReconnect1 = 2222;

        Assert.Equal(1111, vm.Config.Device.AutoReconnectMs[0]);
        Assert.Equal(2222, vm.Config.Device.AutoReconnectMs[1]);
        Assert.Equal(1111, vm.DeviceAutoReconnect0);
        Assert.Equal(2222, vm.DeviceAutoReconnect1);
    }

    [Fact]
    public void Empty_Array_Reports_Zero_And_Setter_Is_A_Noop()
    {
        var vm = new ConfigureViewModel();
        vm.Config.Device = new DeviceConfig("", System.Array.Empty<int>(), "");

        Assert.Equal(0, vm.DeviceAutoReconnect0);
        Assert.Equal(0, vm.DeviceAutoReconnect1);

        vm.DeviceAutoReconnect0 = 5;   // must not throw and must not grow the array
        vm.DeviceAutoReconnect1 = 5;

        Assert.Empty(vm.Config.Device.AutoReconnectMs);
    }

    [Fact]
    public void Shorter_Array_Guards_The_Missing_Index()
    {
        var vm = new ConfigureViewModel();
        vm.Config.Device = new DeviceConfig("", new[] { 7 }, "");

        Assert.Equal(7, vm.DeviceAutoReconnect0);   // index 0 present
        Assert.Equal(0, vm.DeviceAutoReconnect1);   // index 1 missing -> safe 0

        vm.DeviceAutoReconnect1 = 99;               // must not throw, has no slot to write

        Assert.Equal(new[] { 7 }, vm.Config.Device.AutoReconnectMs);
    }
}
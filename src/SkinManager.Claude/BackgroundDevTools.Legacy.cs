using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace SkinManager.Claude;

internal static partial class BackgroundDevTools
{
    // Native UIA exposes LegacyIAccessible (10018). Unused slots retain the Windows SDK vtable order.
    [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IClient
    {
        void Slot0(); void Slot1(); void Slot2();
        INativeElement ElementFromHandle(IntPtr hwnd);
        void Slot4(); void Slot5(); void Slot6(); void Slot7(); void Slot8(); void Slot9();
        void Slot10(); void Slot11(); void Slot12(); void Slot13(); void Slot14(); void Slot15();
        void Slot16(); void Slot17(); void Slot18(); void Slot19();
        INativeCondition CreatePropertyCondition(int property, [MarshalAs(UnmanagedType.Struct)] object value);
    }
    [ComImport, Guid("352ffba8-0973-437c-a61f-f64cafd81df9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface INativeCondition { }
    [ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IElements
    {
        int Length();
        INativeElement GetElement(int index);
    }
    [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface INativeElement
    {
        void Slot0();
        [return: MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_I4)] int[] GetRuntimeId();
        INativeElement? FindFirst(int scope, INativeCondition condition);
        IElements FindAll(int scope, INativeCondition condition);
        void Slot4(); void Slot5(); void Slot6(); void Slot7(); void Slot8();
        void Slot9(); void Slot10(); void Slot11(); void Slot12();
        [return: MarshalAs(UnmanagedType.IUnknown)] object? GetCurrentPattern(int pattern);
    }
    [ComImport, Guid("828055ad-355b-4435-86d5-3b51c14a9b1b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ILegacy
    {
        void Slot0();
        void DoDefaultAction();
    }

    // The WPF UIA wrapper has no LegacyIAccessiblePattern. Resolve the same elements
    // again within the validated document. Never act on a name or automation ID alone.
    private static ILegacy Resolve(nint main, AutomationElement document, Item target)
    {
        var client = (IClient)Activator.CreateInstance(Type.GetTypeFromCLSID(
            new Guid("ff48dba4-60ef-4201-aa87-54103eef594e"), true)!)!;

        INativeElement Match(INativeElement parent, AutomationElement expected, int property, string name)
        {
            var runtime = expected.GetRuntimeId();
            if (runtime is not { Length: > 0 } || name.Length == 0) throw new Stop("unverified");
            var elements = parent.FindAll((int)TreeScope.Descendants, client.CreatePropertyCondition(property, name));
            int count = elements.Length();
            if (count is < 1 or > 16) throw new Pending("legacy");
            INativeElement? match = null;
            for (int index = 0; index < count; ++index)
            {
                var element = elements.GetElement(index);
                if (!runtime.SequenceEqual(element.GetRuntimeId())) continue;
                if (match != null) throw new Stop("ambiguous");
                match = element;
            }
            return match ?? throw new Pending("legacy");
        }

        var root = Match(client.ElementFromHandle(main), document, AutomationElement.NameProperty.Id, document.Current.Name);
        var control = target.Id.Length != 0
            ? Match(root, target.Node, AutomationElement.AutomationIdProperty.Id, target.Id)
            : Match(root, target.Node, AutomationElement.NameProperty.Id, target.Name);
        return control.GetCurrentPattern(10018) as ILegacy ?? throw new Pending("legacy");
    }
}

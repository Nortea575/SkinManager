using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using SkinManager.Core;

namespace SkinManager.Extensions;

internal static class HarnessPublisher
{
    internal const string Name = "Hangzhou DeepSeek Artificial Intelligence Co., Ltd.";

    internal static void Verify(string executable)
    {
        var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        var file = new TrustFile { Size = Marshal.SizeOf<TrustFile>(), Path = executable };
        var trust = new TrustData
        {
            Size = Marshal.SizeOf<TrustData>(),
            UiChoice = 2, // WTD_UI_NONE
            SubjectType = 1, // WTD_CHOICE_FILE
            File = Marshal.AllocHGlobal(file.Size),
            StateAction = 1, // WTD_STATEACTION_VERIFY
            Flags = 0x1000 // WTD_CACHE_ONLY_URL_RETRIEVAL
        };
        try
        {
            Marshal.StructureToPtr(file, trust.File, false);
            if (WinVerifyTrust(-1, ref action, ref trust) != 0)
                throw new InvalidDataException(AppLocalization.Get("DeepSeek Harness 的应用签名未通过 Windows 验证。"));
            var provider = WTHelperProvDataFromStateData(trust.State);
            var signer = provider == 0 ? 0 : WTHelperGetProvSignerFromChain(provider, 0, false, 0);
            var entry = signer == 0 ? 0 : WTHelperGetProvCertFromChain(signer, 0);
            if (entry == 0)
                throw new InvalidDataException(AppLocalization.Get("DeepSeek Harness 的应用签名未通过 Windows 验证。"));
            // CRYPT_PROVIDER_CERT begins with cbStruct and the aligned PCCERT_CONTEXT.
            using var certificate = new X509Certificate2(Marshal.ReadIntPtr(entry, IntPtr.Size));
            if (certificate.GetNameInfo(X509NameType.SimpleName, false) != Name)
                throw new InvalidDataException(AppLocalization.Get("DeepSeek Harness 的应用发布者不匹配。"));
        }
        finally
        {
            trust.StateAction = 2; // WTD_STATEACTION_CLOSE
            WinVerifyTrust(-1, ref action, ref trust);
            Marshal.DestroyStructure<TrustFile>(trust.File);
            Marshal.FreeHGlobal(trust.File);
        }
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern int WinVerifyTrust(nint window, ref Guid action, ref TrustData data);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern nint WTHelperProvDataFromStateData(nint state);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern nint WTHelperGetProvSignerFromChain(nint provider, int index, bool counterSigner, int counterIndex);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern nint WTHelperGetProvCertFromChain(nint signer, int index);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TrustFile
    {
        public int Size;
        public string Path;
        public nint Handle, Subject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public int Size;
        public nint Policy, Sip;
        public int UiChoice, RevocationChecks, SubjectType;
        public nint File;
        public int StateAction;
        public nint State, Url;
        public int Flags, UiContext;
        public nint SignatureSettings;
    }
}

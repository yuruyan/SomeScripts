using System.Runtime.InteropServices;

namespace NTFSAuthCheckService.Authz;

/// <summary>authz.dll / advapi32 互操作声明。</summary>
internal static class Native {
    /// <summary>
    /// AUTHZ_RM_FLAG_NO_AUDIT。调用方没有 SeSecurityPrivilege（普通用户、非提权进程）时，
    /// 传 0 会让 AuthzInitializeResourceManager 失败并返回 1314 ERROR_PRIVILEGE_NOT_HELD。
    /// </summary>
    internal const int AuthzRmFlagNoAudit = 0x00000001;

    [StructLayout(LayoutKind.Sequential)]
    internal struct Luid {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct AuthzAccessRequest {
        public uint DesiredAccess;
        public IntPtr PrincipalSelfSid;
        public IntPtr ObjectTypeList;
        public uint ObjectTypeListLength;
        public IntPtr OptionalArguments;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct AuthzAccessReply {
        public uint ResultListLength;
        public IntPtr GrantedAccessMask;
        public IntPtr SaclEvaluationResults;
        public IntPtr Error;
    }

    [DllImport("authz.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool AuthzInitializeResourceManager(
        int flags,
        IntPtr dynamicAccessCheck,
        IntPtr computeDynamicGroups,
        IntPtr freeDynamicGroups,
        string resourceManagerName,
        out IntPtr resourceManager);

    [DllImport("authz.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool AuthzFreeResourceManager(IntPtr resourceManager);

    [DllImport("authz.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool AuthzInitializeContextFromSid(
        int flags,
        IntPtr userSid,
        IntPtr resourceManager,
        IntPtr expirationTime,
        Luid identifier,
        IntPtr dynamicGroupArgs,
        out IntPtr clientContext);

    [DllImport("authz.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool AuthzFreeContext(IntPtr clientContext);

    [DllImport("authz.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool AuthzAccessCheck(
        int flags,
        IntPtr clientContext,
        ref AuthzAccessRequest request,
        IntPtr auditEvent,
        IntPtr securityDescriptor,
        IntPtr optionalSecurityDescriptors,
        int optionalSecurityDescriptorCount,
        ref AuthzAccessReply reply,
        IntPtr accessCheckResults);
}
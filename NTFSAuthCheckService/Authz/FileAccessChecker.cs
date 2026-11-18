using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;

namespace NTFSAuthCheckService.Authz;

/// <summary>静态 ACL 判定：读安全描述符 + AuthzAccessCheck。</summary>
public static class FileAccessChecker {
    /// <summary>Owner 段是必需的：AuthzAccessCheck 的安全描述符缺少 Owner 会返回 87（参数错误）。</summary>
    private const AccessControlSections RequiredSections =
        AccessControlSections.Access | AccessControlSections.Owner;

    /// <summary>
    /// 读取对象的安全描述符（DACL + Owner），本地约 0.16 ms、SMB 约 2.4 ms。
    /// 安全性描述符与用户无关：多用户判定同一批文件时，每个文件只读一次并复用。
    /// isDirectory 由调用方给出，避免用 Directory.Exists 再发一次 I/O。
    /// </summary>
    public static byte[] ReadSecurityDescriptor(string path, bool isDirectory) {
        return isDirectory
            ? new DirectorySecurity(path, RequiredSections).GetSecurityDescriptorBinaryForm()
            : new FileSecurity(path, RequiredSections).GetSecurityDescriptorBinaryForm();
    }

    /// <summary>
    /// 对已读出的安全描述符做访问检查。复用客户端上下文时约 0.004 ms，
    /// 相当于每文件读取成本的 1/40，因此瓶颈在 I/O 而不在判定。
    /// </summary>
    public static AccessCheckResult Check(
        AuthzClientContext client,
        ReadOnlySpan<byte> securityDescriptor,
        FileAccessRights desiredAccess) {
        ArgumentNullException.ThrowIfNull(client);
        if (securityDescriptor.IsEmpty) {
            throw new ArgumentException("安全描述符为空", nameof(securityDescriptor));
        }

        // 安全描述符与返回缓冲区都放在栈上：一次检查 0 分配。
        unsafe {
            fixed (byte* descriptor = securityDescriptor) {
                uint granted = 0;
                uint saclResult = 0;
                uint error = 0;

                var request = new Native.AuthzAccessRequest { DesiredAccess = (uint)desiredAccess };
                var reply = new Native.AuthzAccessReply {
                    ResultListLength = 1,
                    GrantedAccessMask = (IntPtr)(&granted),
                    SaclEvaluationResults = (IntPtr)(&saclResult),
                    Error = (IntPtr)(&error),
                };

                // 不传 phAccessCheckResults：只有需要对同一安全描述符反复做 MAXIMUM_ALLOWED
                // 缓存时才有意义，常规场景直接复用安全描述符字节更简单。
                if (!Native.AuthzAccessCheck(
                        0, client.Handle, ref request, IntPtr.Zero, (IntPtr)descriptor, IntPtr.Zero, 0,
                        ref reply, IntPtr.Zero)) {
                    throw new Win32Exception(Marshal.GetLastPInvokeError(), "AuthzAccessCheck 失败");
                }

                return new AccessCheckResult(desiredAccess, (FileAccessRights)granted, (int)error);
            }
        }
    }
}
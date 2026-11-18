namespace NTFSAuthCheckService.Authz;

/// <summary>
/// NTFS 对象访问位（ACCESS_MASK）。
/// 注意：AuthzAccessCheck 不会把 GENERIC_READ / GENERIC_ALL 之类的泛型位映射成具体位
/// （它不知道对象类型），所以必须使用下面的具体位。
/// </summary>
[Flags]
public enum FileAccessRights : uint {
    None = 0,

    /// <summary>文件 FILE_READ_DATA；目录 FILE_LIST_DIRECTORY（列目录）。</summary>
    ReadData = 0x0001,

    /// <summary>文件 FILE_WRITE_DATA；目录 FILE_ADD_FILE（建文件）。</summary>
    WriteData = 0x0002,

    /// <summary>文件 FILE_APPEND_DATA；目录 FILE_ADD_SUBDIRECTORY（建子目录）。</summary>
    AppendData = 0x0004,

    ReadExtendedAttributes = 0x0008,
    WriteExtendedAttributes = 0x0010,

    /// <summary>文件 FILE_EXECUTE；目录 FILE_TRAVERSE（穿过目录）。</summary>
    Execute = 0x0020,

    /// <summary>目录 FILE_DELETE_CHILD。</summary>
    DeleteChild = 0x0040,

    ReadAttributes = 0x0080,
    WriteAttributes = 0x0100,

    Delete = 0x0001_0000,
    /// <summary>READ_CONTROL，读 DACL/所有者。</summary>
    ReadPermissions = 0x0002_0000,
    /// <summary>WRITE_DAC。</summary>
    ChangePermissions = 0x0004_0000,
    /// <summary>WRITE_OWNER。</summary>
    TakeOwnership = 0x0008_0000,
    Synchronize = 0x0010_0000,

    /// <summary>读取文件内容的最小门禁位（对应“以读方式打开文件”是否被允许）。</summary>
    Read = ReadData,

    /// <summary>FILE_GENERIC_READ 的典型位组合。</summary>
    ReadFull = ReadData | ReadAttributes | ReadExtendedAttributes | ReadPermissions | Synchronize,

    /// <summary>FILE_GENERIC_WRITE 的典型位组合。</summary>
    WriteFull = WriteData | AppendData | WriteAttributes | WriteExtendedAttributes | ReadPermissions | Synchronize,

    /// <summary>FILE_ALL_ACCESS。</summary>
    All = 0x001F_01FF,
}
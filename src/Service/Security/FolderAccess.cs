using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace AutodeployVspc.Service.Security;

/// <summary>
/// Restricts the plugin's data folder (the "data" folder of its VSPC data root: build store, its key and the
/// deployment engine's data) to SYSTEM, Administrators and the account that runs
/// the service, with inheritance removed:
/// - the service account becomes the owner of the folder and of everything already in it, so a
///   user who created a folder there beforehand cannot grant himself access again;
/// - explicit permissions below the root are removed (everything inherits the root's);
/// - a junction or symbolic link in the tree is refused.
/// Any failure is logged and reported (false): the caller then refuses to store secrets.
/// </summary>
public static class FolderAccess
{
    [SupportedOSPlatform("windows")]
    public static bool Restrict(string folder, ILogger? logger)
    {
        try
        {
            var root = new DirectoryInfo(folder);
            if (root.Exists && root.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                logger?.LogError("{Folder} is a junction or a symbolic link: the plugin does not store data there.", folder);
                return false;
            }
            root.Create();
            var me = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("The service account has no SID.");

            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            foreach (var id in new IdentityReference[]
            {
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                me,
            })
            {
                security.AddAccessRule(new FileSystemAccessRule(id, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            }
            security.SetOwner(me);
            root.SetAccessControl(security);

            // What was there before: owned by the service account, inheriting the root's permissions only.
            return Inherit(root, me, logger);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or InvalidOperationException or PrivilegeNotHeldException or PlatformNotSupportedException)
        {
            logger?.LogError("Could not restrict the access to {Folder}: {Error}. The plugin does not store secrets until it can.", folder, e.Message);
            return false;
        }
    }

    /// <summary>
    /// Each folder is changed before it is listed: one prepared so that the service cannot list it is repaired too.
    /// A folder that still cannot be listed throws, and nothing is stored.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static bool Inherit(DirectoryInfo folder, SecurityIdentifier me, ILogger? logger)
    {
        foreach (var entry in folder.EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0 }))
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                logger?.LogError("{Entry} is a junction or a symbolic link inside the plugin's data folder: remove it.", entry.FullName);
                return false;
            }
            if (entry is DirectoryInfo dir)
            {
                var s = new DirectorySecurity();
                s.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
                s.SetOwner(me);
                dir.SetAccessControl(s);
                if (!Inherit(dir, me, logger)) return false;
            }
            else if (entry is FileInfo file)
            {
                var s = new FileSecurity();
                s.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
                s.SetOwner(me);
                file.SetAccessControl(s);
            }
        }
        return true;
    }

    /// <summary>True when the owner is SYSTEM, the Administrators group or the account of the service.</summary>
    [SupportedOSPlatform("windows")]
    public static bool IsOwnedByAdministrators(FileSystemInfo entry)
    {
        FileSystemSecurity security = entry is DirectoryInfo dir ? dir.GetAccessControl(AccessControlSections.Owner) : ((FileInfo)entry).GetAccessControl(AccessControlSections.Owner);
        return security.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner
            && (owner.IsWellKnown(WellKnownSidType.LocalSystemSid) || owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) || owner == WindowsIdentity.GetCurrent().User);
    }
}

using System.Runtime.InteropServices;
using System.Diagnostics;
using TenchyShell.Core.Applications;

namespace TenchyShell.Win32;

public sealed class WindowsApplicationCatalog : IRefreshableApplicationCatalog
{
    private ApplicationSearchCatalog? catalog;

    public event EventHandler<ApplicationCatalogRefreshMetrics>? Refreshed;

    public IReadOnlyList<ApplicationEntry> GetAll() => GetCatalog().GetAll();

    public IReadOnlyList<ApplicationEntry> Search(string query) => GetCatalog().Search(query);

    public void Refresh()
        => Refresh("refresh");

    public void Refresh(string source)
    {
        var startedAt = Stopwatch.GetTimestamp();
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var shellAttempts = 0;
        var shellFailures = 0;
        var startMenu = DiscoverStartMenuShortcuts().ToArray();
        var comStartedAt = Stopwatch.GetTimestamp();
        var shell = DiscoverShellApplications(ref shellAttempts, ref shellFailures);
        var all = startMenu.Concat(shell).ToArray();
        catalog = new ApplicationSearchCatalog(all);
        Refreshed?.Invoke(this, new ApplicationCatalogRefreshMetrics(
            string.IsNullOrWhiteSpace(source) ? "refresh" : source,
            startMenu.Length,
            shell.Count,
            catalog.GetAll().Count,
            shellAttempts,
            shellFailures,
            Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds,
            Stopwatch.GetElapsedTime(comStartedAt).TotalMilliseconds,
            GC.GetAllocatedBytesForCurrentThread() - allocatedBefore));
    }

    private ApplicationSearchCatalog GetCatalog()
    {
        if (catalog is null)
        {
            Refresh();
        }
        return catalog!;
    }

    private static IEnumerable<ApplicationEntry> DiscoverStartMenuShortcuts()
    {
        var roots = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs")
        };

        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            IEnumerator<string> files;
            try
            {
                files = Directory.EnumerateFiles(root, "*.*", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint
                }).GetEnumerator();
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }

            using (files)
            {
                while (true)
                {
                    string file;
                    try
                    {
                        if (!files.MoveNext()) break;
                        file = files.Current;
                    }
                    catch (IOException) { break; }
                    catch (UnauthorizedAccessException) { break; }
                    var extension = Path.GetExtension(file);

                    if (!extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase) &&
                        !extension.Equals(".url", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var name = Path.GetFileNameWithoutExtension(file);

                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        yield return new ApplicationEntry(name, ApplicationActivationKind.Executable, file);
                    }
                }
            }
        }
    }

    private static List<ApplicationEntry> DiscoverShellApplications(ref int attempts, ref int failures)
    {
        attempts++;
        var applications = new List<ApplicationEntry>();
        object? shell = null;
        object? folder = null;

        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");

            if (shellType is null)
            {
                return applications;
            }

            shell = Activator.CreateInstance(shellType);
            dynamic? dynamicShell = shell;
            folder = dynamicShell?.NameSpace("shell:AppsFolder");
            dynamic? dynamicFolder = folder;

            if (dynamicFolder is null)
            {
                return applications;
            }

            foreach (var item in dynamicFolder.Items())
            {
                string? name = null;
                string? path = null;
                string? appUserModelId = null;
                string? linkTarget = null;

                try
                {
                    name = item.Name as string;
                    path = item.Path as string;
                    appUserModelId = item.ExtendedProperty("System.AppUserModel.ID") as string;
                }
                catch
                {
                    // A shell item can disappear or expose incomplete metadata while enumerating.
                }

                try
                {
                    linkTarget = item.ExtendedProperty("System.Link.TargetParsingPath") as string;
                }
                catch
                {
                    // Not every virtual item exposes a link target.
                }

                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                var application = BuildShellApplication(name, path, appUserModelId, linkTarget, File.Exists);
                if (application is not null) applications.Add(application);
            }
        }
        catch
        {
            failures++;
            // Shell enumeration is optional; Start Menu shortcuts remain available if it fails.
        }
        finally
        {
            ReleaseComObject(folder);
            ReleaseComObject(shell);
        }

        return applications;
    }

    internal static ApplicationEntry? BuildShellApplication(
        string name, string? path, string? appUserModelId, string? linkTarget, Func<string, bool> fileExists)
    {
        if (IsLaunchableFile(path, fileExists))
            return new ApplicationEntry(name, ApplicationActivationKind.Executable, path!);

        const string prefix = "shell:AppsFolder\\";
        var pathId = path?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true ? path[prefix.Length..] : null;
        var packagedId = ApplicationUserModelId.IsPackaged(appUserModelId) ? appUserModelId : pathId;
        if (ApplicationUserModelId.IsPackaged(packagedId))
        {
            return new ApplicationEntry(name, ApplicationActivationKind.ShellApplication, prefix + packagedId, packagedId);
        }

        if (IsLaunchableFile(linkTarget, fileExists))
            return new ApplicationEntry(name, ApplicationActivationKind.Executable, linkTarget!);

        return null;
    }

    private static bool IsLaunchableFile(string? path, Func<string, bool> fileExists)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return false;
        var extension = Path.GetExtension(path);
        return (extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".url", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)) && fileExists(path);
    }

    private static void ReleaseComObject(object? value)
    {
        if (value is not null && Marshal.IsComObject(value))
        {
            Marshal.FinalReleaseComObject(value);
        }
    }
}

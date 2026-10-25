using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Xml.Linq;

namespace CodexStatusbar;

internal sealed record ScheduledStartupStatus(bool Exists, bool Enabled, string? Command,
    DateTime? LastRunTime, int? LastResult, string? Error);

/// <summary>One limited, interactive logon task for this user. No password, service or elevation.</summary>
internal static class ScheduledStartup
{
    private static readonly (string Sid, string Name) Identity = ReadIdentity();
    private static (string Sid, string Name) ReadIdentity()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return (identity.User!.Value, identity.Name);
    }
    internal static string UserSid => Identity.Sid;
    internal static string TaskName => "CodexStatusbar-" + UserSid;
    internal static string InstalledExecutable => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs", "CodexStatusbar", "CodexStatusbar.exe");

    // Task Scheduler preserves principal SIDs but can normalize a logon-trigger SID to DOMAIN\user.
    internal static bool MatchesUser(string? value, string sid, string accountName) =>
        string.Equals(value, sid, StringComparison.OrdinalIgnoreCase)
        || string.Equals(value, accountName, StringComparison.OrdinalIgnoreCase);

    internal static string BuildXml(string executable, string sid)
    {
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        XElement E(string name, object value) => new(ns + name, value);
        return new XDocument(new XElement(ns + "Task", new XAttribute("version", "1.2"),
            E("RegistrationInfo", E("Description", "CodexStatusbar: current-user desktop companion")),
            new XElement(ns + "Triggers",
                new XElement(ns + "LogonTrigger", E("Enabled", true), E("UserId", sid), E("Delay", "PT10S")),
                new XElement(ns + "TimeTrigger", E("Repetition", new XElement(ns + "Interval", "PT1M")),
                    E("StartBoundary", DateTime.Now.AddMinutes(1).ToString("s")), E("Enabled", true))),
            E("Principals", new XElement(ns + "Principal", new XAttribute("id", "User"),
                E("UserId", sid), E("LogonType", "InteractiveToken"), E("RunLevel", "LeastPrivilege"))),
            new XElement(ns + "Settings", E("MultipleInstancesPolicy", "IgnoreNew"),
                E("DisallowStartIfOnBatteries", false), E("StopIfGoingOnBatteries", false),
                E("AllowHardTerminate", true), E("StartWhenAvailable", true),
                E("RunOnlyIfNetworkAvailable", false), E("Enabled", true),
                E("ExecutionTimeLimit", "PT0S"), E("Priority", 7),
                new XElement(ns + "RestartOnFailure", E("Interval", "PT1M"), E("Count", 3))),
            new XElement(ns + "Actions", new XAttribute("Context", "User"),
                new XElement(ns + "Exec", E("Command", executable), E("Arguments", StartupManager.BackgroundArgument),
                    E("WorkingDirectory", Path.GetDirectoryName(executable)!))))).ToString();
    }

    internal static ScheduledStartupStatus Read()
    {
        try
        {
            using var connection = new Connection();
            dynamic task = connection.Track(connection.Root.GetTask(TaskName));
            var xml = XDocument.Parse((string)task.Xml);
            XNamespace ns = xml.Root!.Name.Namespace;
            var exec = xml.Descendants(ns + "Exec").SingleOrDefault();
            var executable = (string?)exec?.Element(ns + "Command");
            var arguments = (string?)exec?.Element(ns + "Arguments") ?? "";
            var logon = xml.Descendants(ns + "LogonTrigger").SingleOrDefault();
            var valid = !string.IsNullOrWhiteSpace(executable) && Path.IsPathFullyQualified(executable)
                && File.Exists(executable) && arguments == StartupManager.BackgroundArgument
                && MatchesUser((string?)logon?.Element(ns + "UserId"), UserSid, Identity.Name)
                && MatchesUser((string?)xml.Descendants(ns + "Principal").SingleOrDefault()?.Element(ns + "UserId"),
                    UserSid, Identity.Name)
                && (string?)xml.Descendants(ns + "LogonType").SingleOrDefault() == "InteractiveToken";
            var triggerEnabled = logon is not null && (string?)logon.Element(ns + "Enabled") != "false";
            var lastRun = (DateTime)task.LastRunTime;
            return new(true, (bool)task.Enabled && triggerEnabled && valid,
                executable is null ? null : $"\"{executable}\" {arguments}".Trim(),
                lastRun.Year > 1900 ? lastRun : null, (int)task.LastTaskResult,
                valid ? null : "Startup task target, arguments or interactive user configuration is invalid.");
        }
        catch (Exception error) when (error.HResult == unchecked((int)0x80070002))
        { return new(false, false, null, null, null, null); }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException or InvalidOperationException
            or IOException or System.Xml.XmlException)
        { return new(false, false, null, null, null, error.Message); }
    }

    internal static bool Enable(string executable, out string? error)
    {
        error = null;
        try
        {
            if (!Path.IsPathFullyQualified(executable) || !File.Exists(executable))
                throw new InvalidOperationException("Startup executable must exist at an absolute path.");
            using var connection = new Connection();
            connection.Track(connection.Root.RegisterTask(TaskName, BuildXml(executable, UserSid),
                6 /* create or update */, UserSid, null, 3 /* interactive token */, null));
            return true;
        }
        catch (Exception failure) when (failure is COMException or UnauthorizedAccessException or InvalidOperationException or IOException)
        { error = failure.Message; return false; }
    }

    internal static bool Disable(out string? error)
    {
        error = null;
        try
        {
            using var connection = new Connection();
            connection.Root.DeleteTask(TaskName, 0);
            return true;
        }
        catch (Exception failure) when (failure.HResult == unchecked((int)0x80070002)) { return true; }
        catch (Exception failure) when (failure is COMException or UnauthorizedAccessException or IOException)
        { error = failure.Message; return false; }
    }

    private sealed class Connection : IDisposable
    {
        private readonly List<object> _objects = [];
        internal dynamic Root { get; }
        internal Connection()
        {
            try
            {
                dynamic service = Track(Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!);
                service.Connect();
                Root = Track(service.GetFolder("\\"));
            }
            catch { Dispose(); throw; }
        }
        internal object Track(object value) { _objects.Add(value); return value; }
        public void Dispose()
        {
            foreach (var value in _objects.AsEnumerable().Reverse())
                if (Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value);
            _objects.Clear();
        }
    }
}

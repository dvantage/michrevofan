using System;
using System.IO;
using System.Security.Principal;

namespace MichrevoFan
{
    static class StartupTask
    {
        const string Name = "MichrevoFan";
        const string ShowName = "MichrevoFan Show";
        const string Arguments = "--minimized";
        const int FileNotFound = unchecked((int)0x80070002);
        const int TaskCreate = 2;
        const int LogonInteractiveToken = 3;
        const int RunLevelHighest = 1;
        const int TriggerLogon = 9;
        const int ActionExec = 0;
        const int InstancesParallel = 0;
        const int InstancesIgnoreNew = 2;

        static readonly string Executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Name, "fanctl.exe");

        public static bool IsEnabled()
        {
            dynamic service = Connect();
            dynamic task = FindTask(service.GetFolder(@"\"), Name, Arguments);
            return task != null && (bool)task.Enabled;
        }

        public static void SetEnabled(bool enabled)
        {
            dynamic service = Connect();
            dynamic folder = service.GetFolder(@"\");
            dynamic task = FindTask(folder, Name, Arguments);
            if (task == null)
            {
                if (enabled) Register(service, folder, true);
            }
            else if ((bool)task.Enabled != enabled)
                task.Enabled = enabled;
        }

        // Installation creates the task by default and keeps the user's choice on upgrade.
        public static void EnsureRegistered()
        {
            dynamic service = Connect();
            dynamic folder = service.GetFolder(@"\");
            if (FindTask(folder, Name, Arguments) == null) Register(service, folder, true);
        }

        public static void EnsureInstalledTasks()
        {
            dynamic service = Connect();
            dynamic folder = service.GetFolder(@"\");
            dynamic startup = FindTask(folder, Name, Arguments);
            dynamic show = FindTask(folder, ShowName, "");
            bool createdStartup = false;
            try
            {
                if (startup == null)
                {
                    Register(service, folder, true);
                    createdStartup = true;
                }
                if (show == null) Register(service, folder, false);
                else if (!(bool)show.Enabled) show.Enabled = true;
            }
            catch
            {
                if (createdStartup)
                {
                    try { folder.DeleteTask(Name, 0); }
                    catch (Exception ex) { Log.Error("не удалось отменить создание задачи автозапуска", ex); }
                }
                throw;
            }
        }

        public static void RemoveInstalledTasks()
        {
            dynamic service = Connect();
            dynamic folder = service.GetFolder(@"\");
            object startup = FindTask(folder, Name, Arguments, false);
            object show = FindTask(folder, ShowName, "", false);
            if (show != null) folder.DeleteTask(ShowName, 0);
            if (startup != null) folder.DeleteTask(Name, 0);
        }

        static object Connect()
        {
            dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
            service.Connect();
            return service;
        }

        static object FindTask(dynamic folder, string name, string arguments, bool requireCurrentUser = true)
        {
            dynamic task;
            try { task = folder.GetTask(name); }
            catch (Exception ex)
            {
                if (ex.HResult == FileNotFound) return null;
                throw;
            }

            dynamic definition = task.Definition;
            if (requireCurrentUser)
                using (WindowsIdentity user = WindowsIdentity.GetCurrent())
                {
                    string taskUser = definition.Principal.UserId;
                    if (!BelongsToUser(taskUser, user))
                        throw new InvalidOperationException("Задача " + name + " принадлежит другой учётной записи Windows.");
                }
            dynamic actions = definition.Actions;
            if ((int)actions.Count != 1) throw UnexpectedAction(name);
            dynamic action = actions.Item(1);
            if ((int)action.Type != ActionExec ||
                !string.Equals((string)action.Path, Executable, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals((string)action.Arguments ?? "", arguments, StringComparison.OrdinalIgnoreCase))
                throw UnexpectedAction(name);
            return task;
        }

        static bool BelongsToUser(string account, WindowsIdentity user)
        {
            if (string.Equals(account, user.User.Value, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(account, user.Name, StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.IsNullOrEmpty(account)) return false;
            try { return user.User.Equals(new NTAccount(account).Translate(typeof(SecurityIdentifier))); }
            catch (IdentityNotMappedException) { return false; }
        }

        static InvalidOperationException UnexpectedAction(string name)
        {
            return new InvalidOperationException("Задача " + name + " запускает другую команду. Проверьте её в Планировщике заданий.");
        }

        static void Register(dynamic service, dynamic folder, bool logon)
        {
            if (!File.Exists(Executable))
                throw new FileNotFoundException("Установите MichrevoFan, чтобы включить автозапуск.", Executable);

            string account;
            using (WindowsIdentity user = WindowsIdentity.GetCurrent()) account = user.Name;
            dynamic definition = CreateDefinition((object)service, account, logon);
            folder.RegisterTaskDefinition(logon ? Name : ShowName, definition, TaskCreate, account, null, LogonInteractiveToken, null);
        }

        static object CreateDefinition(dynamic service, string account, bool logon)
        {
            dynamic definition = service.NewTask(0);
            definition.RegistrationInfo.Description = logon
                ? "MECHREVO iMini fan control: starts at logon" : "MECHREVO iMini fan control: open the window";
            definition.Principal.UserId = account;
            definition.Principal.LogonType = LogonInteractiveToken;
            definition.Principal.RunLevel = RunLevelHighest;

            dynamic action = definition.Actions.Create(ActionExec);
            action.Path = Executable;
            if (logon) action.Arguments = Arguments;

            dynamic settings = definition.Settings;
            settings.Enabled = true;
            settings.DisallowStartIfOnBatteries = false;
            settings.StopIfGoingOnBatteries = false;
            settings.ExecutionTimeLimit = "PT0S";
            settings.MultipleInstances = logon ? InstancesIgnoreNew : InstancesParallel;
            if (logon)
            {
                dynamic trigger = definition.Triggers.Create(TriggerLogon);
                trigger.UserId = account;
                trigger.Delay = "PT10S";
                trigger.Enabled = true;
                settings.RestartInterval = "PT1M";
                settings.RestartCount = 3;
            }
            return definition;
        }
    }
}

using System.Security;

namespace Alyman.Core.Pc;

/// <summary>
/// «يقلع مع ويندوز»: a Task Scheduler task that starts ALYMAN in the background at the technician's logon. The
/// program runs as administrator, and Windows never starts such a program from the Run key (that would need a UAC
/// prompt at every logon); a task with the highest run level starts it without one.
/// </summary>
public static class StartupTask
{
    /// <summary>The task's name in Task Scheduler.</summary>
    public const string Name = "ALYMAN TOOL";

    /// <summary>The argument that starts ALYMAN hidden, beside the clock.</summary>
    public const string TrayArg = "--tray";

    /// <summary>
    /// The task definition (Task Scheduler XML, to be saved as UTF-16). Unlike a task made with plain schtasks it is
    /// never stopped after 3 days, starts on battery too, and starts once only.
    /// </summary>
    /// <param name="user">The account, DOMAIN\user, whose logon starts it.</param>
    /// <param name="exe">The full path of ALYMAN.exe.</param>
    public static string Xml(string user, string exe)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(user);
        ArgumentException.ThrowIfNullOrWhiteSpace(exe);
        string u = SecurityElement.Escape(user), x = SecurityElement.Escape(exe);
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>ALYMAN TOOL بيقلع بالخلفية جنب الساعة ليتعرّف على أي جوال بينوصل</Description></RegistrationInfo>
              <Triggers>
                <LogonTrigger><Enabled>true</Enabled><UserId>{u}</UserId><Delay>PT20S</Delay></LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author"><UserId>{u}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>false</StartWhenAvailable>
                <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec><Command>{x}</Command><Arguments>{TrayArg}</Arguments></Exec>
              </Actions>
            </Task>
            """;
    }
}

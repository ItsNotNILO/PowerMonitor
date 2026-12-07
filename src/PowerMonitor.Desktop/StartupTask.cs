using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace PowerMonitor.Desktop;

/// <summary>
/// Início com o Windows por Agendador de Tarefas: roda ao entrar no Windows, com privilégios elevados e
/// sem pedir confirmação (UAC) a cada vez. A tarefa é criada por XML para poder desligar os limites
/// padrão do agendador (para após 72 h e para ao usar bateria), que derrubariam o programa.
/// </summary>
internal static class StartupTask
{
    public const string DefaultName = "PowerMonitor";

    public static string BuildXml(string exePath, string userId)
    {
        var exe = SecurityElement.Escape(exePath);
        var dir = SecurityElement.Escape(Path.GetDirectoryName(exePath) ?? "");
        var user = SecurityElement.Escape(userId);
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>Inicia o PowerMonitor com o Windows, em segundo plano.</Description>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{user}</UserId>
                  <Delay>PT20S</Delay>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{user}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>true</StartWhenAvailable>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <RunOnlyIfIdle>false</RunOnlyIfIdle>
                <WakeToRun>false</WakeToRun>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{exe}</Command>
                  <Arguments>--background</Arguments>
                  <WorkingDirectory>{dir}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;
    }

    public static bool IsInstalled(string name = DefaultName) =>
        Run("/Query /TN \"" + name + "\"").ExitCode == 0;

    public static (bool Ok, string Message) Install(string exePath, string name = DefaultName)
    {
        var xmlFile = Path.Combine(Path.GetTempPath(), "powermonitor-task-" + Guid.NewGuid().ToString("N") + ".xml");
        try
        {
            File.WriteAllText(xmlFile, BuildXml(exePath, WindowsIdentity.GetCurrent().Name), Encoding.Unicode);
            var r = Run("/Create /TN \"" + name + "\" /XML \"" + xmlFile + "\" /F");
            return (r.ExitCode == 0, r.Output);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
        finally
        {
            try { File.Delete(xmlFile); } catch { }
        }
    }

    public static (bool Ok, string Message) Remove(string name = DefaultName)
    {
        var r = Run("/Delete /TN \"" + name + "\" /F");
        return (r.ExitCode == 0, r.Output);
    }

    public static string ReadXml(string name = DefaultName) => Run("/Query /TN \"" + name + "\" /XML").Output;

    private static (int ExitCode, string Output) Run(string arguments)
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", arguments)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p is null) return (-1, "Não foi possível iniciar o schtasks.exe.");
            var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit();
            return (p.ExitCode, output);
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }
}

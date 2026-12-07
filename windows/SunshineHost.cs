using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Xml;
using Microsoft.Win32;

namespace PrivateNetwork
{
    internal static class SunshineHost
    {
        private const string InstallerResource = "PrivateNetwork.FoundationInstaller.exe";
        private const string InstallerSha256 = "B7A5CA782B2154660501326BCC0721809182C7738908AB95863DE1FF58EF755E";
        private const string CaptureResource = "PrivateNetwork.SunshineCapture.exe";
        private const string CaptureSha256 = "F7F53B2E18830AE68E95A8CC682E35DBF6170BDA20B4443C3B57079C7872B4DE";
        private const string DriverSha256 = "226B9D87C497BE60511A62C9F9EC0886E6F14F4460C36B32F2954C0324AA31ED";
        private const string ServiceName = "SunshineService";
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };

        internal sealed class Host
        {
            internal string Id;
            internal string Name;
            internal string CertificateSha256;
        }

        internal static Host Bind(string username, string password, string backupDirectory)
        {
            EnsureInstalled(backupDirectory);
            using (var installed = new ServiceController(ServiceName))
            {
                Start(installed);
                string state, credentials;
                int port;
                ReadInstallation(out state, out credentials, out port);

                var before = ReadServer(port);
                var node = ReadCredentialFile(credentials);
                if (Matches(node, username, password))
                    return VerifiedHost(before, port, username, password);
                if (before.Busy)
                    throw new InvalidOperationException("Sunshine 正在运行串流应用。结束串流后再次登录即可完成绑定。");

                string snapshot = File.Exists(credentials) ? File.ReadAllText(credentials, Encoding.UTF8) : null;
                bool separateState = !String.Equals(state, credentials, StringComparison.OrdinalIgnoreCase);
                string stateSnapshot = separateState && File.Exists(state) ? File.ReadAllText(state, Encoding.UTF8) : null;
                string backup = Path.Combine(backupDirectory, "sunshine-credentials-" + before.Id + ".json");
                try
                {
                    Stop(installed);
                    node = ReadCredentialFile(credentials);
                    if (!File.Exists(backup))
                    {
                        var previous = new Dictionary<string, object>();
                        foreach (var key in new[] { "username", "salt", "password" })
                            if (node.ContainsKey(key)) previous.Add(key, node[key]);
                        File.WriteAllText(backup, Json.Serialize(previous), new UTF8Encoding(false));
                    }
                    var bytes = new byte[12];
                    using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
                    string salt = Convert.ToBase64String(bytes);
                    node["username"] = username;
                    node["salt"] = salt;
                    node["password"] = PasswordHash(password, salt);
                    var savedState = separateState ? ReadCredentialFile(state) : node;
                    if (SetInitialIdentity(savedState, before.Id) && separateState)
                        WriteState(state, Json.Serialize(savedState));
                    WriteState(credentials, Json.Serialize(node));
                    Start(installed);
                    var after = ReadServer(port);
                    if (before.Id != after.Id || !Matches(ReadCredentialFile(credentials), username, password))
                        throw new InvalidDataException("Sunshine 重启后未通过身份和账号校验。");
                    return VerifiedHost(after, port, username, password);
                }
                catch
                {
                    Stop(installed);
                    if (snapshot == null) File.Delete(credentials);
                    else WriteState(credentials, snapshot);
                    if (separateState)
                    {
                        if (stateSnapshot == null) File.Delete(state);
                        else WriteState(state, stateSnapshot);
                    }
                    Start(installed);
                    ReadServer(port);
                    throw;
                }
            }
        }

        private static void EnsureInstalled(string directory)
        {
            string pending = Path.Combine(directory, "foundation-direct-capture.pending");
            if (!ServiceController.GetServices().Any(service => service.ServiceName == ServiceName))
            {
                if (Process.GetProcessesByName("sunshine").Length != 0)
                    throw new InvalidOperationException("检测到独立运行的 Sunshine。请先结束该实例，再登录绑定。");
                File.WriteAllText(pending, CaptureSha256);
                InstallFoundation(directory);
            }
            if (!File.Exists(pending)) return;
            using (var installed = new ServiceController(ServiceName))
            {
                Start(installed);
                if (ReadServer(47989).Busy)
                    throw new InvalidOperationException("请结束串流后再完成 Zako 直采设置。");
                ApplyDirectCapture(installed);
            }
            File.Delete(pending);
        }

        private static void InstallFoundation(string directory)
        {
            string installer = Path.Combine(directory, "sunshine-" + Guid.NewGuid().ToString("N") + ".exe");
            bool installerRunning = false;
            try
            {
                CopyVerifiedResource(InstallerResource, InstallerSha256, installer);
                const string options = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /RESTARTEXITCODE=3010 /SP- /TYPE=recommended";
                using (var setup = Process.Start(new ProcessStartInfo(installer, options) {
                    UseShellExecute = false, CreateNoWindow = true
                }))
                {
                    installerRunning = !setup.WaitForExit(180000);
                    if (installerRunning)
                        throw new InvalidOperationException("Sunshine 安装仍在运行，完成后可以再次登录。");
                    if (setup.ExitCode == 3010)
                        throw new InvalidOperationException("Sunshine 已安装，重启 Windows 后再次登录即可完成绑定。");
                    if (setup.ExitCode != 0)
                        throw new InvalidOperationException("Foundation Sunshine 安装失败，错误码 " + setup.ExitCode + "。");
                }
            }
            finally { if (!installerRunning) File.Delete(installer); }
        }

        private static void CopyVerifiedResource(string name, string hash, string destination)
        {
            using (var bundled = typeof(SunshineHost).Assembly.GetManifestResourceStream(name))
            using (var sha = SHA256.Create())
            {
                if (bundled == null || Hex(sha.ComputeHash(bundled)) != hash)
                    throw new InvalidDataException("随附的 Sunshine 文件校验失败。");
                bundled.Position = 0;
                using (var file = new FileStream(destination, FileMode.CreateNew, FileAccess.Write))
                    bundled.CopyTo(file);
            }
        }

        private static void ApplyDirectCapture(ServiceController service)
        {
            string exe;
            string config = ActiveConfig(out exe);
            string root = Path.GetDirectoryName(exe);
            var drivers = new[] { Path.Combine(root, "tools", "vdd"), Path.Combine(root, "scripts", "driver", "latest") };
            if (!drivers.Select(path => Path.Combine(path, "ZakoVDD.dll")).Any(path => File.Exists(path) && FileHash(path) == DriverSha256))
                throw new InvalidDataException("Foundation 安装目录没有匹配的 Zako 显示驱动。");
            AllowZakoSettingsRead(Path.Combine(root, "config"));

            string original = File.Exists(config) ? File.ReadAllText(config, Encoding.UTF8) : null;
            string next = exe + "." + Guid.NewGuid().ToString("N") + ".new";
            string backup = next + ".bak";
            try
            {
                CopyVerifiedResource(CaptureResource, CaptureSha256, next);
                var before = ReadServer(47989);
                if (before.Busy) throw new InvalidOperationException("请结束串流后再完成 Zako 直采设置。");
                Stop(service);
                try
                {
                    File.Replace(next, exe, backup);
                    WriteState(config, WithDirectCapture(original ?? ""));
                    Start(service);
                    if (FileHash(exe) != CaptureSha256 || ReadServer(47989).Id != before.Id)
                        throw new InvalidDataException("重启后 Sunshine 直采程序或主机身份校验失败。");
                }
                catch
                {
                    Stop(service);
                    if (File.Exists(backup)) File.Replace(backup, exe, null);
                    if (original == null) File.Delete(config);
                    else WriteState(config, original);
                    Start(service);
                    throw;
                }
                File.Delete(backup);
            }
            finally { File.Delete(next); }
        }

        private static void AllowZakoSettingsRead(string directory)
        {
            using (var driver = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\ZakoTech\ZakoDisplayAdapter"))
            {
                string configured = driver == null ? null : driver.GetValue("VDDPATH") as string;
                if (String.IsNullOrWhiteSpace(configured) ||
                    !String.Equals(Path.GetFullPath(configured).TrimEnd('\\'), directory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Zako 驱动未指向本次安装的虚拟屏配置目录。");
            }
            string path = Path.Combine(directory, "vdd_settings.xml");
            var settings = File.GetAccessControl(path, AccessControlSections.Access);
            var localService = new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null);
            settings.AddAccessRule(new FileSystemAccessRule(localService, FileSystemRights.Read, AccessControlType.Allow));
            File.SetAccessControl(path, settings);
        }

        private static string WithDirectCapture(string input)
        {
            using (var resource = typeof(SunshineHost).Assembly.GetManifestResourceStream("PrivateNetwork.SunshineDirectCapture.conf"))
            using (var reader = new StreamReader(resource, Encoding.UTF8))
            {
                var defaults = reader.ReadToEnd().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                var keys = new HashSet<string>(defaults.Select(line => line.Split('=')[0].Trim()), StringComparer.Ordinal);
                var existing = input.Length == 0 ? new string[0] : input.TrimEnd('\r', '\n').Replace("\r\n", "\n").Split('\n');
                return String.Join(Environment.NewLine, existing.Where(line => !keys.Contains(line.Split('=')[0].Trim())).Concat(defaults)) + Environment.NewLine;
            }
        }

        private static string FileHash(string file)
        {
            using (var data = File.OpenRead(file))
            using (var sha = SHA256.Create())
                return Hex(sha.ComputeHash(data));
        }

        internal static bool CanRestore(string directory, string hostId)
        {
            Guid id;
            return Guid.TryParse(hostId, out id) &&
                File.Exists(Path.Combine(directory, "sunshine-credentials-" + id.ToString("D") + ".json"));
        }

        internal static void Restore(string directory, string hostId)
        {
            string state, credentials;
            int port;
            ReadInstallation(out state, out credentials, out port);
            var current = ReadServer(port);
            if (current.Id != hostId || !CanRestore(directory, current.Id))
                throw new InvalidOperationException("没有找到这台主机的 Sunshine 账号备份。");
            if (current.Busy)
                throw new InvalidOperationException("请结束串流后再恢复 Sunshine 账号。");
            var saved = ReadCredentialFile(Path.Combine(directory, "sunshine-credentials-" + current.Id + ".json"));
            using (var service = new ServiceController(ServiceName))
            {
                string snapshot = null;
                try
                {
                    Stop(service);
                    snapshot = File.ReadAllText(credentials, Encoding.UTF8);
                    var values = ReadCredentialFile(credentials);
                    foreach (var key in new[] { "username", "salt", "password" })
                    {
                        if (saved.ContainsKey(key)) values[key] = saved[key];
                        else values.Remove(key);
                    }
                    WriteState(credentials, Json.Serialize(values));
                    Start(service);
                    if (ReadServer(port).Id != current.Id)
                        throw new InvalidDataException("恢复后的 Sunshine 主机身份发生变化。");
                }
                catch
                {
                    Stop(service);
                    if (snapshot != null) WriteState(credentials, snapshot);
                    Start(service);
                    throw;
                }
            }
        }

        private static bool SetInitialIdentity(Dictionary<string, object> state, string identity)
        {
            object raw;
            state.TryGetValue("root", out raw);
            var root = raw as Dictionary<string, object>;
            if (root == null)
                state["root"] = root = new Dictionary<string, object>();
            if (root.ContainsKey("uniqueid")) return false;
            root["uniqueid"] = identity;
            return true;
        }

        private static void ReadInstallation(out string state, out string credentials, out int port)
        {
            string executable;
            var config = ActiveConfig(out executable);
            string root = Path.GetDirectoryName(config);
            var options = ReadOptions(config);
            state = ResolvePath(root, Value(options, "file_state", "sunshine_state.json"));
            credentials = ResolvePath(root, Value(options, "credentials_file", state));
            if (!Int32.TryParse(Value(options, "port", "47989"), out port) || port < 3 || port > 65000)
                throw new InvalidDataException("Sunshine 端口配置无法识别。");
            if (port != 47989)
                throw new InvalidOperationException("自动绑定需要 Sunshine 使用默认串流端口 47989。");
        }

        private static void Start(ServiceController service)
        {
            service.Refresh();
            if (service.Status == ServiceControllerStatus.Stopped) service.Start();
            service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(75));
        }

        private static void Stop(ServiceController service)
        {
            service.Refresh();
            if (service.Status == ServiceControllerStatus.Running) service.Stop();
            service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(75));
        }

        private static string ActiveConfig(out string executable)
        {
            for (int attempt = 0; ; attempt++)
            {
                using (var query = new ManagementObjectSearcher("SELECT ExecutablePath,CommandLine FROM Win32_Process WHERE Name = 'sunshine.exe'"))
                using (var rows = query.Get())
                {
                    var instances = rows.Cast<ManagementObject>().Where(row => row["ExecutablePath"] is string).ToArray();
                    if (instances.Length == 1)
                    {
                        var process = instances[0];
                        executable = (string)process["ExecutablePath"];
                        string root = Path.GetDirectoryName(executable);
                        string command = Convert.ToString(process["CommandLine"]);
                        var parts = System.Text.RegularExpressions.Regex.Matches(command, "\"([^\"]+)\"|([^\\s]+)");
                        foreach (System.Text.RegularExpressions.Match argument in parts.Cast<System.Text.RegularExpressions.Match>().Skip(1))
                        {
                            string value = argument.Value.Trim('"');
                            if (value.EndsWith(".conf", StringComparison.OrdinalIgnoreCase) && Path.IsPathRooted(value))
                                return value;
                        }
                        return Path.Combine(root, "config", "sunshine.conf");
                    }
                    if (instances.Length > 1)
                        throw new InvalidOperationException("请确认 Windows 只运行一个 Sunshine 实例。");
                }
                if (attempt == 15) throw new InvalidOperationException("Sunshine 服务已启动，但主机进程未就绪。");
                Thread.Sleep(500);
            }
        }

        private static Dictionary<string, string> ReadOptions(string config)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!File.Exists(config)) return result;
            foreach (var line in File.ReadLines(config, Encoding.UTF8))
            {
                string entry = line.Split('#')[0];
                int divider = entry.IndexOf('=');
                if (divider > 0) result[entry.Substring(0, divider).Trim()] = entry.Substring(divider + 1).Trim();
            }
            return result;
        }

        private static string Value(Dictionary<string, string> values, string key, string fallback)
        {
            string value;
            return values.TryGetValue(key, out value) && value.Length > 0 ? value : fallback;
        }

        private static string ResolvePath(string directory, string value)
        {
            return Path.GetFullPath(Path.Combine(directory, value.Trim('"')));
        }

        private sealed class Server
        {
            internal string Id;
            internal string Name;
            internal bool Busy;
        }

        private static Server ReadServer(int port)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    var request = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + "/serverinfo");
                    request.Proxy = null;
                    request.AllowAutoRedirect = false;
                    request.Timeout = 1800;
                    var xml = new XmlDocument { XmlResolver = null };
                    using (var reply = request.GetResponse())
                    using (var reader = XmlReader.Create(reply.GetResponseStream(), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }))
                        xml.Load(reader);
                    Guid id;
                    if (!Guid.TryParse(xml.SelectSingleNode("/root/uniqueid").InnerText, out id))
                        throw new InvalidDataException("Sunshine 主机身份不可用。");
                    return new Server {
                        Id = id.ToString("D"),
                        Name = xml.SelectSingleNode("/root/hostname").InnerText,
                        Busy = xml.SelectSingleNode("/root/state").InnerText.EndsWith("_BUSY", StringComparison.Ordinal)
                    };
                }
                catch (WebException)
                {
                    if (attempt == 14) throw;
                    Thread.Sleep(500);
                }
            }
        }

        private static Host VerifiedHost(Server server, int port, string username, string password)
        {
            port++;
            string fingerprint = null;
            var request = (HttpWebRequest)WebRequest.Create("https://127.0.0.1:" + port + "/api/config");
            request.Proxy = null;
            request.AllowAutoRedirect = false;
            request.Timeout = 3500;
            request.Headers[HttpRequestHeader.Authorization] =
                "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(username + ":" + password));
            request.ServerCertificateValidationCallback = (sender, certificate, chain, errors) =>
            {
                if (certificate == null) return false;
                using (var sha = SHA256.Create())
                    fingerprint = Hex(sha.ComputeHash(certificate.GetRawCertData())).ToLowerInvariant();
                return true;
            };
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
            {
                if (fingerprint == null && request.ServicePoint.Certificate != null)
                    using (var sha = SHA256.Create())
                        fingerprint = Hex(sha.ComputeHash(request.ServicePoint.Certificate.GetRawCertData())).ToLowerInvariant();
                if (fingerprint == null || response.StatusCode != HttpStatusCode.OK ||
                    Json.Deserialize<Dictionary<string, object>>(reader.ReadToEnd()) == null)
                    throw new InvalidOperationException("Sunshine 未接受统一账号。");
            }
            return new Host { Id = server.Id, Name = server.Name, CertificateSha256 = fingerprint };
        }

        private static Dictionary<string, object> ReadCredentialFile(string file)
        {
            return File.Exists(file)
                ? Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(file, Encoding.UTF8))
                : new Dictionary<string, object>();
        }

        private static bool Matches(Dictionary<string, object> values, string username, string password)
        {
            return values.ContainsKey("username") && values.ContainsKey("salt") && values.ContainsKey("password") &&
                String.Equals(Convert.ToString(values["username"]), username, StringComparison.Ordinal) &&
                String.Equals(Convert.ToString(values["password"]), PasswordHash(password, Convert.ToString(values["salt"])),
                    StringComparison.OrdinalIgnoreCase);
        }

        private static string PasswordHash(string password, string salt)
        {
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(password + salt));
                Array.Reverse(hash);
                return Hex(hash);
            }
        }

        private static string Hex(byte[] value)
        {
            return BitConverter.ToString(value).Replace("-", "");
        }

        private static void WriteState(string file, string content)
        {
            string temporary = file + ".private-network-next";
            File.WriteAllText(temporary, content, new UTF8Encoding(false));
            if (File.Exists(file)) File.Replace(temporary, file, null);
            else File.Move(temporary, file);
        }
    }
}

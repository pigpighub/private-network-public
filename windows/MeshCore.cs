using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace PrivateNetwork
{
    internal sealed class MeshCore
    {
        internal readonly bool Test;
        internal readonly string ServiceName;
        internal readonly string DirectoryPath;
        internal readonly string InstallPath;
        private readonly string profilePath;
        private readonly string configDirectory;
        private readonly string configPath;
        private readonly string assistPath;
        private readonly string cli;
        private readonly string core;
        private readonly int rpcPort;
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        private static readonly HttpClient Client = new HttpClient(
            new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(12) };

        internal MeshCore(bool test)
        {
            Test = test;
            ServiceName = test ? "PrivateNetworkCommunityTest" : "PrivateNetworkCommunity";
            DirectoryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), ServiceName);
            InstallPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), ServiceName);
            profilePath = Path.Combine(DirectoryPath, "profile.json");
            configDirectory = Path.Combine(DirectoryPath, "instances");
            configPath = Path.Combine(configDirectory, "account.toml");
            assistPath = Path.Combine(configDirectory, "assist.toml");
            cli = Path.Combine(InstallPath, "easytier-cli.exe");
            core = Path.Combine(InstallPath, "easytier-core.exe");
            rpcPort = test ? 18649 : 18648;
        }

        internal sealed class Profile
        {
            public string username { get; set; }
            public string portal_url { get; set; }
            public string token { get; set; }
            public string toml { get; set; }
            public string assist_toml { get; set; }
            public string sunshine_host_id { get; set; }
        }

        private sealed class Session
        {
            public string token { get; set; }
            public Profile profile { get; set; }
        }

        internal static string Portal(string input)
        {
            Uri uri;
            if (!Uri.TryCreate(input.Trim(), UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps ||
                !String.IsNullOrEmpty(uri.UserInfo) || !String.IsNullOrEmpty(uri.Query) ||
                !String.IsNullOrEmpty(uri.Fragment) || uri.AbsolutePath != "/")
                throw new InvalidOperationException("请输入组网服务器的 HTTPS 地址，例如 https://mesh.example.com。");
            return uri.GetLeftPart(UriPartial.Authority);
        }

        internal async Task<Profile> SignIn(string server, string username, string password)
        {
            string portal = Portal(server);
            string json = Json.Serialize(new { username = username.Trim(), password = password });
            using (var content = new StringContent(json, Encoding.UTF8, "application/json"))
            using (var response = await Client.PostAsync(portal + "/join/api/v1/session", content))
            {
                if ((int)response.StatusCode == 401) throw new InvalidOperationException("组网账号或密码不正确。");
                response.EnsureSuccessStatusCode();
                var session = Json.Deserialize<Session>(await response.Content.ReadAsStringAsync());
                if (session.profile == null || String.IsNullOrEmpty(session.token))
                    throw new InvalidDataException("服务端未返回完整的组网配置。");
                session.profile.token = session.token;
                session.profile.portal_url = portal;
                return session.profile;
            }
        }

        internal async Task Revoke(Profile profile)
        {
            if (String.IsNullOrEmpty(profile.token)) return;
            using (var request = new HttpRequestMessage(HttpMethod.Delete, Portal(profile.portal_url) + "/join/api/v1/session"))
            {
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", profile.token);
                using (var response = await Client.SendAsync(request)) response.EnsureSuccessStatusCode();
            }
        }

        internal async Task BindSunshine(Profile profile, string password)
        {
            var host = await Task.Run(() => SunshineHost.Bind(profile.username, password, DirectoryPath));
            using (var request = new HttpRequestMessage(HttpMethod.Put, Portal(profile.portal_url) + "/join/api/v1/hosts/" + host.Id))
            {
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", profile.token);
                request.Content = new StringContent(Json.Serialize(new {
                    name = host.Name, mesh_name = MeshName(), certificate_sha256 = host.CertificateSha256
                }), Encoding.UTF8, "application/json");
                using (var response = await Client.SendAsync(request)) response.EnsureSuccessStatusCode();
            }
            profile.sunshine_host_id = host.Id;
            WriteAtomically(profilePath, Json.Serialize(profile));
        }

        internal async Task UnbindSunshine(Profile profile)
        {
            if (String.IsNullOrEmpty(profile.sunshine_host_id)) return;
            using (var request = new HttpRequestMessage(HttpMethod.Delete, Portal(profile.portal_url) + "/join/api/v1/hosts/" + profile.sunshine_host_id))
            {
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", profile.token);
                using (var response = await Client.SendAsync(request)) response.EnsureSuccessStatusCode();
            }
        }

        internal async Task RestoreSunshine(Profile profile)
        {
            if (profile == null || String.IsNullOrEmpty(profile.sunshine_host_id)) return;
            await Task.Run(() => SunshineHost.Restore(DirectoryPath, profile.sunshine_host_id));
            await UnbindSunshine(profile);
            profile.sunshine_host_id = null;
            WriteAtomically(profilePath, Json.Serialize(profile));
        }

        internal Profile ReadProfile()
        {
            return File.Exists(profilePath) ? Json.Deserialize<Profile>(File.ReadAllText(profilePath)) : null;
        }

        internal bool Connected
        {
            get
            {
                using (var service = new ServiceController(ServiceName))
                {
                    try { return service.Status == ServiceControllerStatus.Running; }
                    catch (InvalidOperationException) { return false; }
                }
            }
        }

        internal void InstallBinaries(string source)
        {
            Directory.CreateDirectory(InstallPath);
            foreach (string name in new[] { "easytier-core.exe", "easytier-cli.exe", "wintun.dll", "WinDivert64.sys", "Packet.dll" })
            {
                string destination = Path.Combine(InstallPath, name);
                string bundled = Path.Combine(source, name);
                if (!File.Exists(bundled)) throw new FileNotFoundException("安装包缺少组网组件。", name);
                if (!File.Exists(destination)) File.Copy(bundled, destination);
            }
            string module = Path.Combine(source, "PrivateNetwork.psm1");
            string installedModule = Path.Combine(InstallPath, "PrivateNetwork.psm1");
            if (File.Exists(module) && !String.Equals(module, installedModule, StringComparison.OrdinalIgnoreCase))
                File.Copy(module, installedModule, true);
        }

        internal void Connect(Profile profile)
        {
            WithServiceLock(() => ConnectCore(profile));
        }

        private void ConnectCore(Profile profile)
        {
            if (profile == null || String.IsNullOrWhiteSpace(profile.toml))
                throw new InvalidDataException("请先登录或填写组网配置。");
            Directory.CreateDirectory(DirectoryPath);
            var acl = new DirectorySecurity();
            acl.SetAccessRuleProtection(true, false);
            foreach (var sid in new[] { WellKnownSidType.BuiltinAdministratorsSid, WellKnownSidType.LocalSystemSid })
            {
                acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null),
                    FileSystemRights.FullControl, InheritanceFlags.ObjectInherit | InheritanceFlags.ContainerInherit,
                    PropagationFlags.None, AccessControlType.Allow));
            }
            Directory.SetAccessControl(DirectoryPath, acl);

            Directory.CreateDirectory(configDirectory);
            var assistId = String.IsNullOrWhiteSpace(profile.assist_toml) ? (Guid?)null : Guid.NewGuid();
            string config = BuildConfig(profile, assistId);
            var previousConfig = File.Exists(configPath) ? File.ReadAllText(configPath) : null;
            var previousAssist = File.Exists(assistPath) ? File.ReadAllText(assistPath) : null;
            bool wasRunning = Connected;
            bool previouslyInstalled = ServiceInstalled;
            Stop();
            try
            {
                WriteAtomically(configPath, config);
                if (assistId.HasValue)
                    WriteAtomically(assistPath, "instance_name = \"private-network-assist\"\r\ninstance_id = \"" +
                        assistId + "\"\r\n" + profile.assist_toml);
                else File.Delete(assistPath);
                SetUpService();
                StartAndVerify(profile.token != null);
                WriteAtomically(profilePath, Json.Serialize(profile));
            }
            catch
            {
                Stop();
                if (previousConfig != null) WriteAtomically(configPath, previousConfig);
                else File.Delete(configPath);
                if (previousAssist != null) WriteAtomically(assistPath, previousAssist);
                else File.Delete(assistPath);
                if (!previouslyInstalled && ServiceInstalled) RunCli("service -n " + ServiceName + " uninstall");
                if (wasRunning) RunCli("service -n " + ServiceName + " start");
                throw;
            }
        }

        private string BuildConfig(Profile profile, Guid? assistId)
        {
            string nodeName = MeshName();
            string rpc = "rpc_portal = \"127.0.0.1:" + rpcPort + "\"\r\n";
            string device = "instance_name = \"private-network\"\r\ndev_name = \"" + ServiceName + "\"\r\n";
            if (profile.token == null)
                return rpc + device + Regex.Replace(profile.toml, @"(?m)^[ \t]*(?:rpc_portal|dev_name|instance_name)[ \t]*=.*$", "");
            var assist = assistId.HasValue ? "\r\n\r\n[[peer]]\r\nuri = \"ring://" + assistId + "\"" : "";
            return "hostname = \"" + nodeName + "\"\r\n" + rpc + device +
                "listeners = [\"tcp://0.0.0.0:0\", \"udp://0.0.0.0:0\"]\r\n" + profile.toml.TrimEnd() +
                assist + "\r\n\r\n[flags]\r\nrelay_network_whitelist = \"\"\r\nrelay_all_peer_rpc = true\r\n" +
                ManagedWorkers;
        }

        private const string ManagedWorkers = "multi_thread = true\r\nmulti_thread_count = 4\r\n";

        internal static string UpgradeManagedConfig(string config)
        {
            var flags = Regex.Match(config, @"(?ms)^\[flags\][ \t]*\r?\n(?<settings>.*?)(?=^[ \t]*\[|\z)");
            if (!flags.Success)
                throw new InvalidDataException("现有账号组网配置缺少 flags。");

            var settings = flags.Groups["settings"];
            var current = Regex.Replace(settings.Value, @"(?m)^[ \t]*(?:multi_thread|multi_thread_count)[ \t]*=[^\r\n]*(?:\r?\n|\z)", "");
            if (current.Length != 0 && !current.EndsWith("\n", StringComparison.Ordinal))
                current += "\r\n";
            return config.Substring(0, settings.Index) + current + ManagedWorkers +
                config.Substring(settings.Index + settings.Length);
        }

        internal void UpgradeManagedRuntime()
        {
            WithServiceLock(() =>
            {
                var profile = ReadProfile();
                if (profile == null || profile.token == null || !File.Exists(configPath)) return;
                var previous = File.ReadAllText(configPath);
                var next = UpgradeManagedConfig(previous);
                if (String.Equals(previous, next, StringComparison.Ordinal)) return;

                bool wasRunning = Connected;
                Stop();
                try
                {
                    WriteAtomically(configPath, next);
                    if (wasRunning) StartAndVerify(true);
                }
                catch
                {
                    Stop();
                    WriteAtomically(configPath, previous);
                    if (wasRunning) StartAndVerify(false);
                    throw;
                }
            });
        }

        private void WithServiceLock(Action operation)
        {
            using (var mutex = new Mutex(false, @"Global\" + ServiceName + ".Config"))
            {
                bool entered = false;
                try
                {
                    try { entered = mutex.WaitOne(TimeSpan.FromSeconds(30)); }
                    catch (AbandonedMutexException) { entered = true; }
                    if (!entered) throw new InvalidOperationException("组网正在更新，请稍后再试。");
                    operation();
                }
                finally
                {
                    if (entered) mutex.ReleaseMutex();
                }
            }
        }

        private static string MeshName()
        {
            return new String(Environment.MachineName.Where(c => Char.IsLetterOrDigit(c) || c == '-').ToArray());
        }

        private void SetUpService()
        {
            if (ServiceInstalled) return;
            RunCli("service -n " + ServiceName + " install --display-name \"私人组网\" --core-path " +
                Quote(core) + " --service-work-dir " + Quote(DirectoryPath) + " -- -r 127.0.0.1:" + rpcPort +
                " --config-dir " + Quote(configDirectory));
        }

        private bool ServiceInstalled { get { return ServiceController.GetServices().Any(x => x.ServiceName == ServiceName); } }

        private void StartAndVerify(bool verifyWorkers)
        {
            RunCli("service -n " + ServiceName + " start");
            string client = "-p 127.0.0.1:" + rpcPort + " -n private-network ";
            for (int attempt = 0; attempt < 12; attempt++)
            {
                try
                {
                    if (!Connected) throw new InvalidOperationException("组网服务已停止。");
                    RunCli(client + "-o json node info");
                    if (verifyWorkers)
                    {
                        string actual = RunCli(client + "node config");
                        if (!Regex.IsMatch(actual, @"(?m)^multi_thread_count[ \t]*=[ \t]*4[ \t]*\r?$") ||
                            Regex.IsMatch(actual, @"(?m)^multi_thread[ \t]*=[ \t]*false[ \t]*\r?$"))
                            throw new InvalidOperationException("组网服务未载入预期的工作线程设置。");
                    }
                    return;
                }
                catch (InvalidOperationException)
                {
                    if (attempt == 11) throw;
                    System.Threading.Thread.Sleep(500);
                }
            }
        }

        internal void Stop()
        {
            if (!ServiceInstalled) return;
            using (var service = new ServiceController(ServiceName))
            {
                if (service.Status == ServiceControllerStatus.Running ||
                    service.Status == ServiceControllerStatus.Paused)
                {
                    try { service.Stop(); }
                    catch (InvalidOperationException error)
                    {
                        // The core can exit while SCM is delivering the stop request.
                        var win32 = error.InnerException as Win32Exception;
                        if (win32 == null || (win32.NativeErrorCode != 109 && win32.NativeErrorCode != 1062))
                            throw;
                    }
                }
                service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(12));
            }
        }

        internal Profile Disconnect()
        {
            Profile profile = null;
            WithServiceLock(() =>
            {
                profile = ReadProfile();
                Stop();
                if (ServiceInstalled)
                    RunCli("service -n " + ServiceName + " uninstall");
                File.Delete(profilePath);
                File.Delete(configPath);
                File.Delete(assistPath);
            });
            return profile;
        }

        internal string Routes()
        {
            return RunCli("-p 127.0.0.1:" + rpcPort + " -n private-network --no-trunc route list");
        }

        internal string Peers()
        {
            return RunCli("-p 127.0.0.1:" + rpcPort + " -n private-network -o json peer");
        }

        internal async Task<string> ManagedHosts(Profile profile)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Get, Portal(profile.portal_url) + "/join/api/v1/hosts"))
            {
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", profile.token);
                using (var response = await Client.SendAsync(request))
                {
                    response.EnsureSuccessStatusCode();
                    return await response.Content.ReadAsStringAsync();
                }
            }
        }

        private string RunCli(string arguments)
        {
            using (var process = Process.Start(new ProcessStartInfo(cli, arguments) {
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true,
                RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            }))
            {
                var output = process.StandardOutput.ReadToEndAsync();
                var diagnostic = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(10000))
                {
                    process.Kill();
                    throw new InvalidOperationException("组网组件响应超时。");
                }
                if (process.ExitCode != 0)
                {
                    string error = diagnostic.GetAwaiter().GetResult().Trim();
                    throw new InvalidOperationException(String.IsNullOrEmpty(error) ? "组网组件启动失败。" : error);
                }
                return output.GetAwaiter().GetResult();
            }
        }

        private static string Quote(string value) { return "\"" + value + "\""; }

        private static void WriteAtomically(string path, string content)
        {
            string next = path + ".next";
            File.WriteAllText(next, content, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(next, path, null);
            else File.Move(next, path);
        }
    }
}

using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PrivateNetwork
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            ServicePointSetup();
            var mesh = new MeshCore(args.Contains("--test"));
            var appDir = AppDomain.CurrentDomain.BaseDirectory;
            bool controller = Path.GetFileNameWithoutExtension(Application.ExecutablePath).EndsWith("-Controller", StringComparison.OrdinalIgnoreCase);
            try
            {
                mesh.InstallBinaries(appDir);
                if (args.Contains("--verify-connect") && args.Length >= 2)
                {
                    string[] input = File.ReadAllLines(args[args.Length - 1]);
                    if (input.Length != 3) throw new InvalidOperationException("Expected HTTPS origin, username and password.");
                    var profile = mesh.SignIn(input[0], input[1], input[2]).GetAwaiter().GetResult();
                    mesh.Connect(profile);
                    if (args.Contains("--verify-bind")) mesh.BindSunshine(profile, input[2]).GetAwaiter().GetResult();
                    return 0;
                }
                if (args.Contains("--verify-upgrade"))
                {
                    mesh.UpgradeManagedRuntime();
                    return 0;
                }
                if (args.Contains("--verify-disconnect"))
                {
                    mesh.Disconnect();
                    return 0;
                }
                if (args.Contains("--verify-restore"))
                {
                    mesh.RestoreSunshine(mesh.ReadProfile()).GetAwaiter().GetResult();
                    return 0;
                }
                var installed = controller ? null : InstallApp(mesh, appDir);
                if (installed != null)
                {
                    Process.Start(new ProcessStartInfo(installed, mesh.Test ? "--test" : "") { UseShellExecute = true });
                    return 0;
                }
                mesh.UpgradeManagedRuntime();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new NetworkWindow(mesh, controller));
                return 0;
            }
            catch (Exception error)
            {
                if (args.Any(arg => arg.StartsWith("--verify-", StringComparison.Ordinal)))
                {
                    File.WriteAllText(Path.Combine(appDir, "verification-error.txt"), error.ToString());
                }
                else
                {
                    MessageBox.Show(error.Message, "私人组网", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                return 1;
            }
        }

        private static void ServicePointSetup()
        {
            System.Net.ServicePointManager.SecurityProtocol = System.Net.SecurityProtocolType.Tls12;
        }

        private static string InstallApp(MeshCore mesh, string source)
        {
            string running = Application.ExecutablePath;
            string installed = Path.Combine(mesh.InstallPath, "Private-Network.exe");
            if (String.Equals(running, installed, StringComparison.OrdinalIgnoreCase)) return null;
            string incoming = installed + ".next";
            File.Copy(running, incoming, true);
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (File.Exists(installed)) File.Replace(incoming, installed, null);
                    else File.Move(incoming, installed);
                    break;
                }
                catch (IOException)
                {
                    if (attempt == 20) throw;
                    System.Threading.Thread.Sleep(250);
                }
            }
            string version = Path.Combine(source, "version.txt");
            if (File.Exists(version)) File.Copy(version, Path.Combine(mesh.InstallPath, "version.txt"), true);
            return installed;
        }
    }

    internal sealed class NetworkWindow : Form
    {
        private readonly MeshCore mesh;
        private readonly TextBox server = new TextBox { Width = 342 };
        private readonly TextBox username = new TextBox { Width = 342 };
        private readonly TextBox password = new TextBox { Width = 342, UseSystemPasswordChar = true };
        private readonly CheckBox syncSunshine = new CheckBox { Text = "同步 Sunshine 管理账号", Checked = true, AutoSize = true };
        private readonly TextBox manual = new TextBox { Multiline = true, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true, Dock = DockStyle.Fill };
        private readonly Label status = new Label { AutoSize = false, Height = 38, Dock = DockStyle.Top, TextAlign = ContentAlignment.MiddleLeft };
        private readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill };
        private readonly Button connect = new Button { Text = "登录并连接", AutoSize = true };
        private readonly Button disconnect = new Button { Text = "退出组网", AutoSize = true };
        private readonly Button routes = new Button { Text = "查看连接", AutoSize = true };
        private readonly Button update = new Button { Text = "发布页", AutoSize = true };
        private readonly Button restore = new Button { Text = "恢复原 Sunshine 账号", AutoSize = true, Visible = false };

        internal NetworkWindow(MeshCore core, bool controller)
        {
            mesh = core;
            Text = controller ? "私人组网 · 控制端" : "私人组网 · 被控端";
            ClientSize = new Size(496, 390);
            MinimumSize = new Size(480, 340);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 9);
            var main = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16) };
            var account = new TabPage("账号登录") { Padding = new Padding(12) };
            var fields = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            foreach (var control in new Control[] {
                new Label { Text = "组网服务器（HTTPS）", AutoSize = true }, server,
                new Label { Text = "组网账号", AutoSize = true }, username,
                new Label { Text = "组网密码", AutoSize = true, Margin = new Padding(3, 10, 3, 0) }, password,
                syncSunshine, restore
            }) fields.Controls.Add(control);
            account.Controls.Add(fields);
            var custom = new TabPage("手动配置") { Padding = new Padding(12) };
            custom.Controls.Add(manual);
            custom.Controls.Add(new Label { Text = "粘贴账号门户提供的 EasyTier TOML 配置。", Dock = DockStyle.Top, Height = 28 });
            tabs.TabPages.AddRange(new[] { account, custom });
            var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(0, 10, 0, 0) };
            actions.Controls.AddRange(new Control[] { connect, disconnect, routes, update });
            string controllerPassword = null;
            if (controller)
            {
                syncSunshine.Checked = false;
                syncSunshine.Visible = false;
                var open = new Button { Text = "连接电脑", AutoSize = true };
                open.Click += async (sender, args) => await Perform(() => Controller.Open(this, mesh, controllerPassword));
                actions.Controls.Add(open);
            }
            main.Controls.Add(tabs);
            main.Controls.Add(actions);
            main.Controls.Add(status);
            Controls.Add(main);
            AcceptButton = connect;
            tabs.SelectedIndexChanged += (sender, args) => connect.Text = tabs.SelectedIndex == 0 ? "登录并连接" : "保存并连接";
            connect.Click += async (sender, args) => await Perform(async () =>
            {
                MeshCore.Profile profile;
                string sunshinePassword = null;
                if (tabs.SelectedIndex == 0)
                {
                    profile = await mesh.SignIn(server.Text, username.Text, password.Text);
                    if (controller) controllerPassword = password.Text;
                    if (syncSunshine.Checked) sunshinePassword = password.Text;
                    password.Clear();
                }
                else profile = new MeshCore.Profile { toml = manual.Text };
                var previous = mesh.ReadProfile();
                if (controller && previous != null && !String.IsNullOrEmpty(previous.sunshine_host_id))
                {
                    if (previous.username != profile.username || previous.portal_url != profile.portal_url)
                        throw new InvalidOperationException("这台电脑的被控服务已绑定其他账号，请在被控端解除后再切换。");
                    profile.sunshine_host_id = previous.sunshine_host_id;
                }
                await Task.Run(() => mesh.Connect(profile));
                if (previous != null && previous.token != null)
                    try
                    {
                        if (!controller && (sunshinePassword == null || previous.username != profile.username || previous.portal_url != profile.portal_url))
                            await mesh.UnbindSunshine(previous);
                        await mesh.Revoke(previous);
                    }
                    catch (System.Net.Http.HttpRequestException) { }
                if (sunshinePassword != null) await mesh.BindSunshine(profile, sunshinePassword);
            });
            disconnect.Click += async (sender, args) => await Perform(async () =>
            {
                var currentProfile = mesh.ReadProfile();
                if (controller && currentProfile != null && !String.IsNullOrEmpty(currentProfile.sunshine_host_id))
                    throw new InvalidOperationException("这台电脑还在接收远程控制，请从被控端退出组网。");
                var profile = await Task.Run(() => mesh.Disconnect());
                if (profile != null && profile.token != null)
                    try { if (!controller) await mesh.UnbindSunshine(profile); await mesh.Revoke(profile); }
                    catch (System.Net.Http.HttpRequestException) { }
            });
            routes.Click += async (sender, args) => await Perform(async () =>
            {
                var details = await Task.Run(() => mesh.Routes());
                using (var window = new Form { Text = "连接与路由", Width = 950, Height = 420, StartPosition = FormStartPosition.CenterParent })
                {
                    window.Controls.Add(new TextBox {
                        Multiline = true, Dock = DockStyle.Fill, ReadOnly = true, WordWrap = false,
                        ScrollBars = ScrollBars.Both, Text = details, Font = new Font("Consolas", 9)
                    });
                    window.ShowDialog(this);
                }
            });
            update.Click += async (sender, args) => await Perform(() => WindowsUpdate.CheckAndInstall(this, mesh));
            restore.Click += async (sender, args) => await Perform(async () =>
            {
                await mesh.RestoreSunshine(mesh.ReadProfile());
                syncSunshine.Checked = false;
            });
            var current = mesh.ReadProfile();
            if (current != null)
            {
                username.Text = current.username ?? "";
                server.Text = current.portal_url ?? "";
                if (current.token == null) { tabs.SelectedIndex = 1; manual.Text = current.toml; }
            }
            ShowStatus(null);
        }

        private async Task Perform(Func<Task> action)
        {
            status.Text = "正在处理…";
            foreach (Control input in new Control[] { tabs, connect, disconnect, routes, update, restore }) input.Enabled = false;
            string error = null;
            try { await action(); }
            catch (Exception problem) { error = problem.Message; }
            finally
            {
                foreach (Control input in new Control[] { tabs, connect, disconnect, routes, update, restore }) input.Enabled = true;
                ShowStatus(error);
            }
        }

        private void ShowStatus(string error)
        {
            var current = mesh.ReadProfile();
            if (error != null)
            {
                status.Text = error;
                status.ForeColor = Color.Firebrick;
            }
            else
            {
                status.ForeColor = Color.FromArgb(34, 69, 84);
                status.Text = mesh.Connected
                    ? "组网服务已启动 · " + (current == null ? "" : current.username ?? "手动配置") +
                        (current != null && current.sunshine_host_id != null ? " · Sunshine 已绑定" : "")
                    : "尚未连接";
            }
            disconnect.Enabled = current != null;
            routes.Enabled = mesh.Connected;
            restore.Visible = current != null && SunshineHost.CanRestore(mesh.DirectoryPath, current.sunshine_host_id);
        }
    }
}

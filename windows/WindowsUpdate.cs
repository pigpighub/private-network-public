using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PrivateNetwork
{
    internal static class WindowsUpdate
    {
        internal static Task CheckAndInstall(Form window, MeshCore mesh)
        {
            Process.Start(new ProcessStartInfo("https://github.com/pigpighub/private-network-public/releases") {
                UseShellExecute = true
            });
            return Task.FromResult(0);
        }
    }
}

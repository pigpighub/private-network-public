package com.limelight.utils.easytier

import android.content.Context
import android.content.ContextWrapper
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import android.util.Log
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import com.easytier.jni.EasyTierJNI
import com.limelight.binding.crypto.AndroidCryptoProvider
import com.limelight.nvstream.http.AutomaticHostPairing
import com.limelight.nvstream.http.ComputerDetails
import com.limelight.nvstream.http.NvHTTP
import com.limelight.nvstream.http.PairingManager
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith
import java.net.InetSocketAddress
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.Socket

/** Runs with the tablet's existing app configuration and does not change its active VPN. */
@RunWith(AndroidJUnit4::class)
class NoVpnNetworkDeviceTest {
    @Test fun connectsWithoutReplacingTheExistingVpn() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val cm = context.getSystemService(Context.CONNECTIVITY_SERVICE) as ConnectivityManager
        fun vpnNetworks() = cm.allNetworks.filter {
            cm.getNetworkCapabilities(it)?.hasTransport(NetworkCapabilities.TRANSPORT_VPN) == true
        }.toSet()
        val before = vpnNetworks()
        val stored = context.getSharedPreferences("easytier_preferences", Context.MODE_PRIVATE)
            .getString("toml_config_string", null)
        assertNotNull("Network configuration was not provided", stored)
        val config = EasyTierTomlCodec.build(EasyTierTomlCodec.parseConfig(stored!!))
        try {
            assertEquals("EasyTier native instance did not start", 0, EasyTierJNI.runNetworkInstance(config))
            var peers = 0
            repeat(30) {
                val raw = EasyTierJNI.collectNetworkInfos()
                val root = runCatching { JSONObject(raw) }.getOrNull()
                val instance = root?.optJSONObject("map")?.optJSONObject("Default")
                peers = instance?.optJSONArray("routes")?.length() ?: 0
                if (peers > 0) return@repeat
                Thread.sleep(1000)
            }
            assertTrue("No peers became visible", peers > 0)
            assertEquals("Existing VPN changed while starting EasyTier", before, vpnNetworks())
            Log.i("RemoteNoVpnTest", "EasyTier started with $peers visible routes; VPN unchanged")

            val targetName = InstrumentationRegistry.getArguments().getString("target_host")
            if (!targetName.isNullOrBlank()) {
                var targetIp: String? = null
                var targetPeerId: Long? = null
                for (attempt in 0 until 30) {
                    val root = runCatching { JSONObject(EasyTierJNI.collectNetworkInfos()) }.getOrNull()
                    val routes = root?.optJSONObject("map")?.optJSONObject("Default")?.optJSONArray("routes")
                    if (routes != null) {
                        for (i in 0 until routes.length()) {
                            val route = routes.getJSONObject(i)
                            if (route.optString("hostname").contains(targetName, ignoreCase = true)) {
                                val addr = route.optJSONObject("ipv4_addr")?.optJSONObject("address")?.optInt("addr")
                                if (addr != null) {
                                    targetIp = "${(addr ushr 24) and 255}.${(addr ushr 16) and 255}.${(addr ushr 8) and 255}.${addr and 255}"
                                    targetPeerId = route.optLong("peer_id")
                                    break
                                }
                            }
                        }
                    }
                    if (targetIp != null) break
                    Thread.sleep(1000)
                }
                assertNotNull("Target computer was not discovered", targetIp)
                EasyTierJNI.stopAllInstances()
                Thread.sleep(1000)
                val local = LocalPeerForwarding.allocate(emptyMap(), targetIp!!)
                var forwardedConfig = LocalPeerForwarding.appendToConfig(config, mapOf(targetIp!! to local))
                val basePort = InstrumentationRegistry.getArguments().getString("base_port")?.toIntOrNull() ?: 47989
                if (basePort != 47989) {
                    for (port in listOf(basePort - 5, basePort, basePort + 1)) {
                        forwardedConfig += "\n[[port_forward]]\nproto = \"tcp\"\nbind_addr = \"$local:$port\"\ndst_addr = \"$targetIp:$port\"\n"
                    }
                }
                val echoPort = InstrumentationRegistry.getArguments().getString("udp_echo_port")?.toIntOrNull()
                // 48001 must use the production microphone forward, not a test-only rule.
                if (echoPort != null && echoPort in 1024..65535 && echoPort != 48001) {
                    forwardedConfig += "\n[[port_forward]]\nproto = \"udp\"\nbind_addr = \"$local:$echoPort\"\ndst_addr = \"$targetIp:$echoPort\"\n"
                }
                val burstPort = InstrumentationRegistry.getArguments().getString("udp_burst_port")?.toIntOrNull()
                if (burstPort != null && burstPort in 1024..65535) {
                    forwardedConfig += "\n[[port_forward]]\nproto = \"udp\"\nbind_addr = \"$local:$burstPort\"\ndst_addr = \"$targetIp:$burstPort\"\n"
                }
                assertEquals("EasyTier forwarding instance did not start", 0, EasyTierJNI.runNetworkInstance(forwardedConfig))
                var connected = false
                for (attempt in 0 until 30) {
                    try {
                        Socket().use { socket ->
                            socket.connect(InetSocketAddress(local, basePort), 1500)
                            socket.soTimeout = 2000
                            socket.getOutputStream().write("GET /serverinfo HTTP/1.0\r\nHost: localhost\r\n\r\n".toByteArray())
                            val response = socket.getInputStream().bufferedReader().readLine()
                            connected = response?.contains("200") == true
                        }
                    } catch (_: Exception) { Thread.sleep(1000) }
                    if (connected) break
                }
                assertTrue("The computer's Sunshine HTTP endpoint did not respond through the local forward", connected)
                assertEquals("Existing VPN changed during forwarding", before, vpnNetworks())
                Log.i("RemoteNoVpnTest", "Target computer responded over the app-local forward; VPN unchanged")
                val username = InstrumentationRegistry.getArguments().getString("pair_username")
                val password = InstrumentationRegistry.getArguments().getString("pair_password")
                if (username != null && password != null) {
                    context.getSharedPreferences(AutomaticHostPairing.PREFS, Context.MODE_PRIVATE).edit()
                        .putString(AutomaticHostPairing.USERNAME, username)
                        .putString(AutomaticHostPairing.PASSWORD, password).commit()
                    // Use a separate app-private directory, leaving the real app identity untouched.
                    val testContext = object : ContextWrapper(context) {
                        override fun getFilesDir() = context.getDir("automatic_pairing_test", Context.MODE_PRIVATE)
                    }
                    val crypto = AndroidCryptoProvider(testContext)
                    val http = NvHTTP(ComputerDetails.AddressTuple(local, basePort), basePort - 5,
                        "test-client", "Moonlight automatic pairing test", null, crypto)
                    val pin = PairingManager.generatePinString()
                    val worker = Thread {
                        AutomaticHostPairing.submit(local, basePort, username, password, pin, "Moonlight test")
                    }.apply { start() }
                    val pair = try { http.pairingManager.pair(http.getServerInfo(true), pin, true) }
                    finally { worker.interrupt() }
                    assertEquals("Automatic host pairing failed", PairingManager.PairState.PAIRED, pair.state)
                    assertNotNull("Pairing did not return a server certificate", http.pairingManager.pairedCert)
                    Log.i("RemoteNoVpnTest", "Automatic pairing completed without a PIN prompt")
                }
                if (echoPort != null) {
                    DatagramSocket().use { udp ->
                        udp.soTimeout = 5000
                        val payload = "remote-no-vpn-udp".toByteArray()
                        udp.send(DatagramPacket(payload, payload.size, InetAddress.getByName(local), echoPort))
                        val response = DatagramPacket(ByteArray(128), 128)
                        udp.receive(response)
                        assertEquals("remote-no-vpn-udp", String(response.data, 0, response.length))
                    }
                    Log.i("RemoteNoVpnTest", "Target UDP echo responded through the app-local forward")
                }
                if (burstPort != null) {
                    val directHost = InstrumentationRegistry.getArguments().getString("direct_host")
                    val destinations = mutableListOf<Pair<String, String>>()
                    if (!directHost.isNullOrBlank()) destinations.add("direct" to directHost)
                    destinations.add("forward" to local)
                    for ((label, host) in destinations) for (rate in listOf(4, 12, 30)) {
                        DatagramSocket().use { udp ->
                            udp.receiveBufferSize = 4 * 1024 * 1024
                            udp.soTimeout = 6000
                            val expected = rate * 1000000 * 3 / (8 * 1200)
                            val command = "$rate,3,1200".toByteArray()
                            udp.send(DatagramPacket(command, command.size, InetAddress.getByName(host), burstPort))
                            val seen = HashSet<Int>()
                            val deadline = System.nanoTime() + 7_000_000_000L
                            while (System.nanoTime() < deadline) {
                                val packet = DatagramPacket(ByteArray(1400), 1400)
                                try { udp.receive(packet) } catch (_: java.net.SocketTimeoutException) { break }
                                if (packet.length == 1200) {
                                    val n = java.nio.ByteBuffer.wrap(packet.data, 0, 4).int
                                    if (n in 0 until expected) seen.add(n)
                                } else if (String(packet.data, 0, packet.length).startsWith("END,")) break
                            }
                            Log.i("RemoteNoVpnTest", "UDP burst $label rate=$rate received=${seen.size} expected=$expected")
                        }
                        Thread.sleep(300)
                    }
                }
                var direct = false
                var transport = "unknown"
                var endpoint = "unknown"
                val observeSeconds = InstrumentationRegistry.getArguments().getString("observe_seconds")?.toIntOrNull() ?: 0
                for (attempt in 0..observeSeconds.coerceIn(0, 60)) {
                    val root = runCatching { JSONObject(EasyTierJNI.collectNetworkInfos()) }.getOrNull()
                    val nodes = root?.optJSONObject("map")?.optJSONObject("Default")?.optJSONArray("peers")
                    if (nodes != null) for (i in 0 until nodes.length()) {
                        val connections = nodes.getJSONObject(i).optJSONArray("conns") ?: continue
                        for (j in 0 until connections.length()) {
                            val connection = connections.getJSONObject(j)
                            if (connection.optLong("peer_id") == targetPeerId) {
                                direct = true
                                val tunnel = connection.optJSONObject("tunnel")
                                transport = tunnel?.optString("tunnel_type") ?: "unknown"
                                endpoint = tunnel?.optJSONObject("remote_addr")?.optString("url") ?: "unknown"
                            }
                        }
                    }
                    if (direct) break
                    if (attempt < observeSeconds) Thread.sleep(1000)
                }
                Log.i("RemoteNoVpnTest", "Target direct=$direct transport=$transport endpoint=$endpoint")
            }
        } finally {
            EasyTierJNI.stopAllInstances()
        }
    }
}

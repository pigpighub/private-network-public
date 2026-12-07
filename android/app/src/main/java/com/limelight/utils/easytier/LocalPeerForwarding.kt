package com.limelight.utils.easytier

import com.limelight.BuildConfig
import org.json.JSONArray
import org.json.JSONObject

/** Builds app-local forwards without claiming Android's system VPN. */
internal object LocalPeerForwarding {
    // Sunshine's default HTTP, HTTPS, RTSP, USB and file sharing ports.
    private val tcpPorts = listOf(47984, 47989, 47990, 47996, 48010, 48020)
    // Sunshine's default video, control, audio and microphone ports.
    private val udpPorts = listOf(47998, 47999, 48000, 48001, 48002)

    fun validIpv4(value: String): Boolean {
        val parts = value.split('.')
        return parts.size == 4 && parts.all { part ->
            part.isNotEmpty() && part.all { it in '0'..'9' } &&
                (part.toIntOrNull()?.let { it in 0..255 } == true)
        }
    }

    fun allocate(existing: Map<String, String>, peer: String): String {
        require(validIpv4(peer)) { "Invalid peer address" }
        existing[peer]?.let { return it }
        val used = existing.values.toSet()
        // The installed private build starts in the low half of the shared loopback range.
        val firstSubnet = if (BuildConfig.CNA_PUBLIC_BETA) 128 else 0
        for (subnet in firstSubnet until 256) {
            for (host in 1..254) {
                val candidate = "127.77.$subnet.$host"
                if (candidate !in used) return candidate
            }
        }
        error("No local addresses remain")
    }

    fun rulesJson(peer: String, local: String): String {
        require(validIpv4(peer) && validIpv4(local) && local.startsWith("127."))
        val result = JSONArray()
        for ((protocol, ports) in listOf("tcp" to tcpPorts, "udp" to udpPorts)) {
            for (port in ports) {
                result.put(JSONObject().put("proto", protocol)
                    .put("bind_addr", "$local:$port").put("dst_addr", "$peer:$port"))
            }
        }
        return result.toString()
    }

    fun appendToConfig(config: String, mappings: Map<String, String>): String = buildString {
        append(config.trimEnd()).append('\n')
        for ((peer, local) in mappings.toSortedMap()) {
            require(validIpv4(peer) && validIpv4(local) && local.startsWith("127."))
            for ((protocol, ports) in listOf("tcp" to tcpPorts, "udp" to udpPorts)) {
                for (port in ports) {
                    append("\n[[port_forward]]\n")
                    append("proto = \"").append(protocol).append("\"\n")
                    append("bind_addr = \"").append(local).append(':').append(port).append("\"\n")
                    append("dst_addr = \"").append(peer).append(':').append(port).append("\"\n")
                }
            }
        }
    }
}

package com.limelight.utils.easytier

import org.junit.Assert.*
import org.junit.Test
import org.json.JSONArray

class LocalPeerForwardingTest {
    @Test fun givesDifferentPeersStableIndependentLocalAddresses() {
        val first = LocalPeerForwarding.allocate(emptyMap(), "10.42.8.6")
        val mappings = mapOf("10.42.8.6" to first)
        assertEquals(first, LocalPeerForwarding.allocate(mappings, "10.42.8.6"))
        assertNotEquals(first, LocalPeerForwarding.allocate(mappings, "172.20.4.9"))
    }

    @Test fun forwardsControlAndMediaToTheSelectedPeer() {
        val config = LocalPeerForwarding.appendToConfig("[flags]\nno_tun = true", mapOf("172.20.4.9" to "127.77.0.1"))
        assertTrue(config.contains("bind_addr = \"127.77.0.1:47989\""))
        assertTrue(config.contains("dst_addr = \"172.20.4.9:47989\""))
        assertTrue(config.contains("bind_addr = \"127.77.0.1:47998\""))
        assertTrue(config.contains("dst_addr = \"172.20.4.9:48010\""))
        assertTrue(config.contains("proto = \"udp\"\nbind_addr = \"127.77.0.1:48001\"\ndst_addr = \"172.20.4.9:48001\""))
    }

    @Test fun rejectsMalformedPeerAddress() {
        assertThrows(IllegalArgumentException::class.java) { LocalPeerForwarding.allocate(emptyMap(), "10.0.0.999") }
    }

    @Test fun liveRulesMatchStartupForwardingForEveryPort() {
        val peer = "172.20.4.9"
        val local = "127.77.0.1"
        val startup = LocalPeerForwarding.appendToConfig("[flags]", mapOf(peer to local))
        val rules = JSONArray(LocalPeerForwarding.rulesJson(peer, local))
        assertEquals(11, rules.length())
        for (index in 0 until rules.length()) {
            val rule = rules.getJSONObject(index)
            assertTrue(startup.contains("proto = \"${rule.getString("proto")}\"\nbind_addr = \"${rule.getString("bind_addr")}\"\ndst_addr = \"${rule.getString("dst_addr")}\""))
        }
    }
}

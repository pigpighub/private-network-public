package com.easytier.jni

import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Test

class VpnIpv4NetworkTest {
    @Test
    fun derivesRoutesForDifferentPrefixLengths() {
        assertEquals("10.220.42.0", VpnIpv4Network.networkAddress("10.220.42.17", 24))
        assertEquals("10.220.32.0", VpnIpv4Network.networkAddress("10.220.42.17", 20))
        assertEquals("192.168.1.128", VpnIpv4Network.networkAddress("192.168.1.254", 25))
        assertEquals("192.168.1.254", VpnIpv4Network.networkAddress("192.168.1.254", 32))
        assertEquals("0.0.0.0", VpnIpv4Network.networkAddress("10.220.42.17", 0))
    }

    @Test
    fun rejectsInvalidAddressesAndPrefixes() {
        assertThrows(IllegalArgumentException::class.java) { VpnIpv4Network.networkAddress("10.2.3.256", 24) }
        assertThrows(IllegalArgumentException::class.java) { VpnIpv4Network.networkAddress("10.2.3", 24) }
        assertThrows(IllegalArgumentException::class.java) { VpnIpv4Network.networkAddress("10.2.3.4", 33) }
        assertThrows(IllegalArgumentException::class.java) { VpnIpv4Network.networkAddress("10.2.3.4", -1) }
    }
}

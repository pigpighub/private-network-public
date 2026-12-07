package com.easytier.jni

/** Converts a virtual interface address into the network address Android expects for a route. */
internal object VpnIpv4Network {
    fun networkAddress(address: String, prefixLength: Int): String {
        require(prefixLength in 0..32) { "Invalid IPv4 prefix length: $prefixLength" }
        val octets = address.split('.')
        require(octets.size == 4) { "Invalid IPv4 address: $address" }
        val bytes = octets.map { octet ->
            require(octet.isNotEmpty() && octet.all { it in '0'..'9' }) { "Invalid IPv4 address: $address" }
            val number = octet.toIntOrNull()
            require(number != null && number in 0..255) { "Invalid IPv4 address: $address" }
            number
        }
        val addressBits = bytes.fold(0L) { result, octet -> (result shl 8) or octet.toLong() }
        val mask = if (prefixLength == 0) 0L else (0xffffffffL shl (32 - prefixLength)) and 0xffffffffL
        val network = addressBits and mask
        return listOf(24, 16, 8, 0).joinToString(".") { shift -> ((network shr shift) and 0xff).toString() }
    }
}

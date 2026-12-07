package com.limelight.utils.easytier

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class BootstrapProfileTest {
    @Test fun installsOnlyWhenExistingConfigIsMissing() {
        assertTrue(BootstrapProfile.shouldInstall(null, "config"))
        assertTrue(BootstrapProfile.shouldInstall("  ", "config"))
        assertFalse(BootstrapProfile.shouldInstall("existing", "config"))
        assertFalse(BootstrapProfile.shouldInstall(null, " "))
    }
}

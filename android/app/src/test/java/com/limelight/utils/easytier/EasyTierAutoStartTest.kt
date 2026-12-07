package com.limelight.utils.easytier

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class EasyTierAutoStartTest {
    @Test fun startsAnExistingConfiguration() {
        assertTrue(EasyTierAutoStart.shouldStart("instance_name = \"Default\""))
    }

    @Test fun doesNotStartAProfileThatHasNotBeenConfigured() {
        assertFalse(EasyTierAutoStart.shouldStart(null))
        assertFalse(EasyTierAutoStart.shouldStart(" \n"))
    }
}

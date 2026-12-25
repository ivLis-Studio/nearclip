package studio.ivlis.nearclip

import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertFalse
import org.junit.jupiter.api.Assertions.assertTrue
import org.junit.jupiter.api.Test
import studio.ivlis.nearclip.core.model.DeviceRule
import studio.ivlis.nearclip.core.model.Platform
import studio.ivlis.nearclip.core.model.RuleKind
import studio.ivlis.nearclip.core.model.RuleKind.CODE
import studio.ivlis.nearclip.core.model.RuleKind.FILE
import studio.ivlis.nearclip.core.model.RuleKind.IMAGE
import studio.ivlis.nearclip.core.model.RuleKind.LINK
import studio.ivlis.nearclip.core.model.RuleKind.TEXT
import studio.ivlis.nearclip.ui.devices.Rules

/** The switches of "What this device gets" (DESIGN §9.12). */
class RulesTest {
    private fun DeviceRule.without(vararg kinds: RuleKind, platform: String) =
        kinds.fold(this) { rule, kind -> Rules.switched(rule, kind, on = false, platform) }

    @Test
    fun copiedFilesHaveASwitchOnComputersOnly() {
        assertEquals(listOf(TEXT, LINK, IMAGE, FILE, CODE), Rules.kinds(Platform.MAC))
        assertEquals(Rules.kinds(Platform.MAC), Rules.kinds(Platform.WINDOWS))
        assertEquals(listOf(TEXT, LINK, IMAGE, CODE), Rules.kinds(Platform.IOS))
        assertEquals(Rules.kinds(Platform.IOS), Rules.kinds(Platform.ANDROID))
    }

    @Test
    fun everythingOnIsNoRule() {
        val some = DeviceRule().without(TEXT, platform = Platform.MAC)
        assertEquals(setOf(LINK, IMAGE, FILE, CODE), some.kinds)
        assertEquals(DeviceRule(), Rules.switched(some, TEXT, on = true, Platform.MAC))
    }

    @Test
    fun timesStayWhenAKindChanges() {
        val rule = DeviceRule(times = Rules.FIRST_TIMES)
        assertEquals(DeviceRule(setOf(TEXT, IMAGE, FILE, CODE), Rules.FIRST_TIMES), rule.without(LINK, platform = Platform.MAC))
    }

    @Test
    fun aPhoneGetsCopiedFilesUnlessItGetsNothing() {
        val links = DeviceRule().without(TEXT, IMAGE, CODE, platform = Platform.ANDROID)
        assertEquals(setOf(LINK, FILE), links.kinds)
        val nothing = links.without(LINK, platform = Platform.ANDROID)
        assertEquals(emptySet<RuleKind>(), nothing.kinds)
        assertFalse(nothing.isEmpty)
        // The switches decide, and not the way there.
        assertEquals(links, Rules.switched(nothing, LINK, on = true, Platform.ANDROID))
    }

    @Test
    fun aRuleWithoutCopiedFilesLooksTheSameOnAPhone() {
        val links = DeviceRule(setOf(LINK))
        assertTrue(Rules.has(links, LINK))
        assertEquals(setOf(TEXT, LINK, FILE), Rules.switched(links, TEXT, on = true, Platform.IOS).kinds)
    }

    @Test
    fun theWeekBeginsAsInTheCalendar() {
        assertEquals(listOf(1, 2, 3, 4, 5, 6, 7), Rules.week("mon"))
        assertEquals(listOf(7, 1, 2, 3, 4, 5, 6), Rules.week("sun"))
        assertEquals(listOf(6, 7, 1, 2, 3, 4, 5), Rules.week("sat"))
        assertEquals(listOf(1, 2, 3, 4, 5, 6, 7), Rules.week(""))
    }
}

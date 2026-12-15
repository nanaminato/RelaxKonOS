package app.relaxkonos.mobile.ui.theme

import androidx.compose.material3.ColorScheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.mutableStateOf
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.foundation.text.selection.LocalTextSelectionColors
import androidx.compose.foundation.text.selection.TextSelectionColors
import androidx.compose.ui.graphics.compositeOver
import androidx.compose.ui.graphics.toPixelMap
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.test.captureToImage
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.assertIsSelected
import app.relaxkonos.mobile.ui.common.ListRow
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.test.junit4.createComposeRule
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

class PaletteContrastTest {
    @get:Rule val rule = createComposeRule()

    @Test fun switchingModesReplacesBothMaterialAndStatusColors() {
        val mode = mutableStateOf(ColorMode.Light to false)
        lateinit var selection: TextSelectionColors
        lateinit var scheme: ColorScheme
        lateinit var status: RelaxKonColors
        rule.setContent {
            RelaxKonOSTheme(mode.value.first, mode.value.second) {
                ListRow("Report.txt", Modifier.testTag("selectedRow"), subtitle = "/work",
                    supporting = "File · 12 KB", selected = true)
                val selected = LocalTextSelectionColors.current
                val field = OutlinedTextFieldDefaults.colors()
                val colors = MaterialTheme.colorScheme
                val extras = MaterialTheme.relaxKon
                SideEffect {
                    assertEquals(selected, field.textSelectionColors)
                    selection = selected
                    scheme = colors
                    status = extras
                }
            }
        }
        for (choice in listOf(ColorMode.Light to false, ColorMode.Dark to false,
            ColorMode.Dark to true, ColorMode.Light to true, ColorMode.Light to false)) {
            rule.runOnIdle { mode.value = choice }
            val pixels = rule.onNodeWithTag("selectedRow").assertIsSelected().captureToImage().toPixelMap()
            val rowFill = pixels[pixels.width - 3, pixels.height / 2]
            val indicator = pixels[1, pixels.height / 2]
            rule.runOnIdle {
                val (theme, high) = choice
                val dark = theme == ColorMode.Dark
                val expected = if (dark) {
                    if (high) RelaxKonDarkHighContrast else RelaxKonDark
                } else if (high) RelaxKonLightHighContrast else RelaxKonLight
                assertEquals(expected.surface, scheme.surface)
                assertEquals(if (dark) darkRelaxKonColors(high) else lightRelaxKonColors(high), status)
                fun verify(role: String, ink: Color, fill: Color) {
                    val a = ink.luminance()
                    val b = fill.luminance()
                    val ratio = (maxOf(a, b) + 0.05f) / (minOf(a, b) + 0.05f)
                    val minimum = if (high) 7f else 4.5f
                    assertTrue("$choice $role: $ratio", ink.alpha == 1f && fill.alpha == 1f && ratio >= minimum)
                }
                with(scheme) {
                    verify("selected title", onSurface, rowFill)
                    verify("selected details", onSurfaceVariant, rowFill)
                    verify("selected indicator", indicator, rowFill)
                    assertEquals(primary, indicator)
                    verify("primary", onPrimary, primary)
                    verify("primaryContainer", onPrimaryContainer, primaryContainer)
                    verify("secondary", onSecondary, secondary)
                    verify("secondaryContainer", onSecondaryContainer, secondaryContainer)
                    verify("tertiary", onTertiary, tertiary)
                    verify("tertiaryContainer", onTertiaryContainer, tertiaryContainer)
                    verify("error", onError, error)
                    verify("errorContainer", onErrorContainer, errorContainer)
                    verify("surfaceVariant", onSurfaceVariant, surfaceVariant)
                    verify("inverseSurface", inverseOnSurface, inverseSurface)
                    listOf(surface, surfaceContainerLowest, surfaceContainerLow, surfaceContainer,
                        surfaceContainerHigh, surfaceContainerHighest).forEachIndexed { i, fill ->
                        verify("surface[$i]", onSurface, fill)
                        verify("selected text[$i]", onSurface, selection.backgroundColor.compositeOver(fill))
                        verify("selection handle[$i]", selection.handleColor, fill)
                        verify("secondary text[$i]", onSurfaceVariant, fill)
                        verify("action[$i]", primary, fill)
                        verify("error[$i]", error, fill)
                        verify("success[$i]", status.success, fill)
                        verify("warning[$i]", status.warning, fill)
                        verify("info[$i]", status.info, fill)
                    }
                }
                with(status) {
                    verify("success", onSuccess, success)
                    verify("successContainer", onSuccessContainer, successContainer)
                    verify("warning", onWarning, warning)
                    verify("warningContainer", onWarningContainer, warningContainer)
                    verify("info", onInfo, info)
                    verify("infoContainer", onInfoContainer, infoContainer)
                }
            }
        }
    }
}

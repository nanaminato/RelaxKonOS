package app.relaxkonos.mobile.ui.more

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.RadioButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.ui.common.ScreenHeader
import app.relaxkonos.mobile.ui.common.SectionGroup
import app.relaxkonos.mobile.ui.common.SectionLabel
import app.relaxkonos.mobile.ui.common.SwitchOption
import app.relaxkonos.mobile.ui.common.appContainer
import app.relaxkonos.mobile.ui.theme.AppLanguage
import app.relaxkonos.mobile.ui.theme.AppearanceState
import app.relaxkonos.mobile.ui.theme.ColorMode
import app.relaxkonos.mobile.ui.theme.Spacing
import app.relaxkonos.mobile.ui.theme.TerminalType
import app.relaxkonos.mobile.ui.theme.applyAppLanguage

/**
 * Appearance and language.
 *
 * Both settings are read back from `AppearanceState`, which persists before it reports the new value,
 * so what the screen shows is always what a restart would restore. The language change is applied
 * immediately through AppCompat, which recreates the activity — the session and the vaults live on the
 * application, so the user is not asked for a fingerprint again.
 *
 * Each group is captioned from outside its surface. The radio marks the selected option and is also the
 * row's trailing control, so the whole row is the target — a radio that only responds to a tap on a
 * 20dp circle is a needless miss.
 */
@Composable
fun AppearanceScreen(
    onBack: (() -> Unit)?,
    modifier: Modifier = Modifier,
    titleRes: Int = R.string.appearance_title,
) {
    val appearance = appContainer().appearance

    val scroll = rememberScrollState()
    Column(modifier.fillMaxSize().padding(Spacing.lg), verticalArrangement = Arrangement.spacedBy(Spacing.md)) {
        ScreenHeader(title = stringResource(titleRes), onBack = onBack)
        BoxWithConstraints(Modifier.weight(1f).fillMaxWidth()) {
            val wide = maxWidth >= 680.dp * LocalDensity.current.fontScale.coerceAtLeast(1f)
            if (wide) {
                Row(Modifier.fillMaxWidth().verticalScroll(scroll), horizontalArrangement = Arrangement.spacedBy(Spacing.lg)) {
                    Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(Spacing.lg)) {
                        ColourOptions(appearance)
                        TerminalOptions(appearance)
                    }
                    Column(Modifier.weight(1f)) { LanguageOptions(appearance) }
                }
            } else {
                Column(Modifier.fillMaxWidth().verticalScroll(scroll), verticalArrangement = Arrangement.spacedBy(Spacing.lg)) {
                    ColourOptions(appearance)
                    LanguageOptions(appearance)
                    TerminalOptions(appearance)
                }
            }
        }
    }
}

@Composable
private fun ColourOptions(appearance: AppearanceState) {
    Column(verticalArrangement = Arrangement.spacedBy(Spacing.xs)) {
        SectionLabel(stringResource(R.string.appearance_color_mode))
        SectionGroup {
            Column(Modifier.selectableGroup(), verticalArrangement = Arrangement.spacedBy(Spacing.xs)) {
                ChoiceRow(R.string.appearance_color_follow_system, appearance.colorMode == ColorMode.FollowSystem) {
                    appearance.setColorMode(ColorMode.FollowSystem)
                }
                ChoiceRow(R.string.appearance_color_light, appearance.colorMode == ColorMode.Light) {
                    appearance.setColorMode(ColorMode.Light)
                }
                ChoiceRow(R.string.appearance_color_dark, appearance.colorMode == ColorMode.Dark) {
                    appearance.setColorMode(ColorMode.Dark)
                }
            }
            SwitchOption(appearance.highContrast, stringResource(R.string.appearance_high_contrast),
                onCheckedChange = appearance::setHighContrast)
        }
    }
}

@Composable
private fun LanguageOptions(appearance: AppearanceState) {
    Column(verticalArrangement = Arrangement.spacedBy(Spacing.xs)) {
        SectionLabel(stringResource(R.string.appearance_language))
        SectionGroup(Modifier.selectableGroup()) {
            ChoiceRow(R.string.appearance_language_follow_system, appearance.language == AppLanguage.FollowSystem) {
                appearance.setLanguage(AppLanguage.FollowSystem)
                applyAppLanguage(AppLanguage.FollowSystem)
            }
            ChoiceRow(R.string.appearance_language_english, appearance.language == AppLanguage.English) {
                appearance.setLanguage(AppLanguage.English)
                applyAppLanguage(AppLanguage.English)
            }
            ChoiceRow(R.string.appearance_language_chinese, appearance.language == AppLanguage.Chinese) {
                appearance.setLanguage(AppLanguage.Chinese)
                applyAppLanguage(AppLanguage.Chinese)
            }
            ChoiceRow(R.string.appearance_language_japanese, appearance.language == AppLanguage.Japanese) {
                appearance.setLanguage(AppLanguage.Japanese)
                applyAppLanguage(AppLanguage.Japanese)
            }
        }
        Text(
            stringResource(R.string.appearance_language_note),
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            modifier = Modifier.padding(horizontal = Spacing.md),
        )
    }
}

@Composable
private fun TerminalOptions(appearance: AppearanceState) {
    Column(verticalArrangement = Arrangement.spacedBy(Spacing.xs)) {
        SectionLabel(stringResource(R.string.terminal_type))
        SectionGroup(Modifier.selectableGroup()) {
            ChoiceRow(R.string.terminal_type_native, appearance.terminalType == TerminalType.Native) {
                appearance.setTerminalType(TerminalType.Native)
            }
            ChoiceRow(R.string.terminal_type_xterm, appearance.terminalType == TerminalType.Xterm) {
                appearance.setTerminalType(TerminalType.Xterm)
            }
        }
    }
}

@Composable
private fun ChoiceRow(labelRes: Int, selected: Boolean, onSelect: () -> Unit) {
    val colors = MaterialTheme.colorScheme
    Row(
        Modifier.fillMaxWidth().heightIn(min = 56.dp).clip(MaterialTheme.shapes.medium)
            .background(if (selected) colors.secondaryContainer else colors.surfaceContainerLowest)
            .selectable(selected, role = Role.RadioButton) { if (!selected) onSelect() }
            .padding(horizontal = Spacing.md, vertical = Spacing.sm),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(Spacing.md),
    ) {
        Text(stringResource(labelRes), Modifier.weight(1f),
            color = if (selected) colors.onSecondaryContainer else colors.onSurface)
        RadioButton(selected, onClick = null)
    }
}

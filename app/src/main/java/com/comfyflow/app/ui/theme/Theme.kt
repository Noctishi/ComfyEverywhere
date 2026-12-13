package com.comfyflow.app.ui.theme

import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Typography
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.Immutable
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.sp
import com.comfyflow.app.data.ThemeMode

@Immutable
data class ComfyExtendedColors(
    val bgDeep: Color,
    val surfaceCard: Color,
    val surfaceElevated: Color,
    val borderSubtle: Color,
    val accentPrimary: Color,
    val accentCyan: Color,
    val statusGreen: Color,
    val statusAmber: Color,
    val statusRed: Color,
    val textPrimary: Color,
    val textSecondary: Color,
    // Solid fills used with white button labels in both themes.
    val actionFill: Color = Color(0xFF604BE4),
    val dangerFill: Color = Color(0xFFBE2346)
)

private val DarkExtended = ComfyExtendedColors(
    bgDeep = Color(0xFF0D0F16),
    surfaceCard = Color(0xFF161922),
    surfaceElevated = Color(0xFF202430),
    borderSubtle = Color(0xFF303544),
    accentPrimary = Color(0xFFAFA5FF),
    accentCyan = Color(0xFF71D9F8),
    statusGreen = Color(0xFF53D9AE),
    statusAmber = Color(0xFFFBC378),
    statusRed = Color(0xFFFF8999),
    textPrimary = Color(0xFFF4F6FF),
    textSecondary = Color(0xFFB7BFD3)
)

private val LightExtended = ComfyExtendedColors(
    bgDeep = Color(0xFFF3F5FA),
    surfaceCard = Color(0xFFFFFFFF),
    surfaceElevated = Color(0xFFF0F2F8),
    borderSubtle = Color(0xFFD9DEEA),
    accentPrimary = Color(0xFF5644C9),
    accentCyan = Color(0xFF006E91),
    statusGreen = Color(0xFF087854),
    statusAmber = Color(0xFF975300),
    statusRed = Color(0xFFBE2346),
    textPrimary = Color(0xFF171A2B),
    textSecondary = Color(0xFF505B73)
)

val LocalComfyColors = staticCompositionLocalOf { DarkExtended }

private val DarkColorScheme = darkColorScheme(
    primary = DarkExtended.accentPrimary,
    onPrimary = Color(0xFF1B1641),
    primaryContainer = Color(0xFF2C294D),
    onPrimaryContainer = DarkExtended.accentPrimary,
    secondary = DarkExtended.accentCyan,
    onSecondary = Color(0xFF092831),
    secondaryContainer = Color(0xFF153747),
    onSecondaryContainer = DarkExtended.accentCyan,
    background = DarkExtended.bgDeep,
    onBackground = DarkExtended.textPrimary,
    surface = DarkExtended.surfaceCard,
    onSurface = DarkExtended.textPrimary,
    surfaceContainerLowest = DarkExtended.bgDeep,
    surfaceContainerLow = DarkExtended.surfaceCard,
    surfaceContainer = DarkExtended.surfaceCard,
    surfaceContainerHigh = DarkExtended.surfaceElevated,
    surfaceContainerHighest = Color(0xFF292F40),
    surfaceVariant = DarkExtended.surfaceElevated,
    onSurfaceVariant = DarkExtended.textSecondary,
    outline = Color(0xFF58637D),
    outlineVariant = DarkExtended.borderSubtle,
    error = DarkExtended.statusRed,
    onError = Color(0xFF410D19)
)

private val LightColorScheme = lightColorScheme(
    primary = LightExtended.accentPrimary,
    onPrimary = Color(0xFFFFFFFF),
    primaryContainer = Color(0xFFECE9FF),
    onPrimaryContainer = LightExtended.accentPrimary,
    secondary = LightExtended.accentCyan,
    onSecondary = Color(0xFFFFFFFF),
    secondaryContainer = Color(0xFFDAF4FD),
    onSecondaryContainer = LightExtended.accentCyan,
    background = LightExtended.bgDeep,
    onBackground = LightExtended.textPrimary,
    surface = LightExtended.surfaceCard,
    onSurface = LightExtended.textPrimary,
    surfaceContainerLowest = LightExtended.bgDeep,
    surfaceContainerLow = LightExtended.surfaceCard,
    surfaceContainer = LightExtended.surfaceCard,
    surfaceContainerHigh = LightExtended.surfaceElevated,
    surfaceContainerHighest = Color(0xFFE6EAF5),
    surfaceVariant = LightExtended.surfaceElevated,
    onSurfaceVariant = LightExtended.textSecondary,
    outline = Color(0xFFA6AFC3),
    outlineVariant = LightExtended.borderSubtle,
    error = LightExtended.statusRed,
    onError = Color(0xFFFFFFFF)
)

private val ComfyTypography = Typography(
    headlineMedium = TextStyle(
        fontWeight = FontWeight.Bold,
        fontSize = 24.sp,
        lineHeight = 32.sp,
        letterSpacing = (-0.3).sp
    ),
    titleLarge = TextStyle(
        fontWeight = FontWeight.SemiBold,
        fontSize = 19.sp,
        lineHeight = 26.sp,
        letterSpacing = (-0.2).sp
    ),
    titleMedium = TextStyle(
        fontWeight = FontWeight.SemiBold,
        fontSize = 15.sp,
        lineHeight = 21.sp
    ),
    bodyMedium = TextStyle(
        fontWeight = FontWeight.Normal,
        fontSize = 14.sp,
        lineHeight = 20.sp
    ),
    labelMedium = TextStyle(
        fontWeight = FontWeight.Medium,
        fontSize = 12.sp,
        lineHeight = 16.sp
    ),
    labelSmall = TextStyle(
        fontWeight = FontWeight.Medium,
        fontSize = 11.sp,
        lineHeight = 14.sp
    )
)

@Composable
fun ComfyFlowTheme(
    themeMode: ThemeMode,
    content: @Composable () -> Unit
) {
    val isDark = when (themeMode) {
        ThemeMode.DARK -> true
        ThemeMode.LIGHT -> false
        ThemeMode.SYSTEM -> isSystemInDarkTheme()
    }
    val colorScheme = if (isDark) DarkColorScheme else LightColorScheme
    val extended = if (isDark) DarkExtended else LightExtended

    CompositionLocalProvider(LocalComfyColors provides extended) {
        MaterialTheme(
            colorScheme = colorScheme,
            typography = ComfyTypography,
            content = content
        )
    }
}

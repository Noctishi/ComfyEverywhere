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
    val textSecondary: Color
)

private val DarkExtended = ComfyExtendedColors(
    bgDeep = Color(0xFF0B0D12),
    surfaceCard = Color(0xFF131722),
    surfaceElevated = Color(0xFF1B2130),
    borderSubtle = Color(0xFF252D40),
    accentPrimary = Color(0xFF7C6CFF),
    accentCyan = Color(0xFF38BDF8),
    statusGreen = Color(0xFF22C55E),
    statusAmber = Color(0xFFF59E0B),
    statusRed = Color(0xFFF43F5E),
    textPrimary = Color(0xFFF1F5F9),
    textSecondary = Color(0xFF94A3B8)
)

private val LightExtended = ComfyExtendedColors(
    bgDeep = Color(0xFFF6F7FB),
    surfaceCard = Color(0xFFFFFFFF),
    surfaceElevated = Color(0xFFEEF1F7),
    borderSubtle = Color(0xFFE2E8F0),
    accentPrimary = Color(0xFF6352F6),
    accentCyan = Color(0xFF0284C7),
    statusGreen = Color(0xFF16A34A),
    statusAmber = Color(0xFFD97706),
    statusRed = Color(0xFFE11D48),
    textPrimary = Color(0xFF0F172A),
    textSecondary = Color(0xFF64748B)
)

val LocalComfyColors = staticCompositionLocalOf { DarkExtended }

private val DarkColorScheme = darkColorScheme(
    primary = Color(0xFF7C6CFF),
    onPrimary = Color(0xFFFFFFFF),
    primaryContainer = Color(0xFF282256),
    onPrimaryContainer = Color(0xFFD9D4FF),
    secondary = Color(0xFF38BDF8),
    onSecondary = Color(0xFF072330),
    secondaryContainer = Color(0xFF142D3C),
    onSecondaryContainer = Color(0xFFC2EBFF),
    background = Color(0xFF0B0D12),
    onBackground = Color(0xFFF1F5F9),
    surface = Color(0xFF131722),
    onSurface = Color(0xFFF1F5F9),
    surfaceVariant = Color(0xFF1B2130),
    onSurfaceVariant = Color(0xFF94A3B8),
    outline = Color(0xFF2A3347),
    error = Color(0xFFF43F5E),
    onError = Color(0xFFFFFFFF)
)

private val LightColorScheme = lightColorScheme(
    primary = Color(0xFF6352F6),
    onPrimary = Color(0xFFFFFFFF),
    primaryContainer = Color(0xFFEBE8FF),
    onPrimaryContainer = Color(0xFF231775),
    secondary = Color(0xFF0284C7),
    onSecondary = Color(0xFFFFFFFF),
    secondaryContainer = Color(0xFFE0F2FE),
    onSecondaryContainer = Color(0xFF0C4A6E),
    background = Color(0xFFF6F7FB),
    onBackground = Color(0xFF0F172A),
    surface = Color(0xFFFFFFFF),
    onSurface = Color(0xFF0F172A),
    surfaceVariant = Color(0xFFEEF1F7),
    onSurfaceVariant = Color(0xFF64748B),
    outline = Color(0xFFCBD5E1),
    error = Color(0xFFE11D48),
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

package com.comfyflow.app.ui.screens

import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.MutableTransitionState
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.slideInVertically
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.comfyflow.app.R
import com.comfyflow.app.data.ConnectionTestResult
import com.comfyflow.app.data.ServerProfile
import com.comfyflow.app.ui.components.ServerEditorForm
import com.comfyflow.app.ui.theme.LocalComfyColors

@Composable
fun OnboardingScreen(
    onTestConnection: suspend (ServerProfile) -> ConnectionTestResult,
    onSaveProfile: (ServerProfile) -> Unit
) {
    val colors = LocalComfyColors.current
    val initialDraft = remember { ServerProfile(name = "主力电脑 ComfyUI") }

    val entrance = remember { MutableTransitionState(false).apply { targetState = true } }

    Box(
        contentAlignment = Alignment.TopCenter,
        modifier = Modifier
            .fillMaxSize()
            .background(colors.bgDeep)
            .statusBarsPadding()
            .navigationBarsPadding()
            .imePadding()
    ) {
        Column(
            verticalArrangement = Arrangement.spacedBy(16.dp),
            modifier = Modifier
                .widthIn(max = 560.dp)
                .verticalScroll(rememberScrollState())
                .padding(16.dp)
        ) {
            Surface(
                color = Color(0xFF211B50),
                shape = RoundedCornerShape(22.dp),
                modifier = Modifier.fillMaxWidth()
            ) {
                Box(contentAlignment = Alignment.CenterEnd) {
                    Image(
                        painter = painterResource(R.drawable.flow_mark),
                        contentDescription = null,
                        contentScale = ContentScale.FillWidth,
                        modifier = Modifier.fillMaxWidth(0.45f).height(128.dp)
                    )
                    Column(
                        verticalArrangement = Arrangement.spacedBy(5.dp),
                        modifier = Modifier.align(Alignment.CenterStart)
                            .fillMaxWidth(0.56f).padding(start = 18.dp, top = 16.dp, bottom = 16.dp)
                    ) {
                        Text(
                            "Comfy\nEverywhere",
                            style = MaterialTheme.typography.headlineMedium,
                            fontSize = 21.sp,
                            lineHeight = 25.sp,
                            color = Color.White
                        )
                        Text("ComfyUI 移动工作台", style = MaterialTheme.typography.labelMedium, color = Color(0xFFCDC8FF))
                    }
                }
            }

            AnimatedVisibility(
                visibleState = entrance,
                enter = fadeIn(tween(200)) + slideInVertically(tween(220)) { it / 30 }
            ) {
                Surface(
                    color = colors.surfaceCard,
                    border = BorderStroke(1.dp, colors.borderSubtle),
                    shape = RoundedCornerShape(22.dp),
                    modifier = Modifier.fillMaxWidth()
                ) {
                    Column(modifier = Modifier.padding(16.dp)) {
                        Text("连接服务器", style = MaterialTheme.typography.titleLarge, color = colors.textPrimary)
                        Spacer(Modifier.height(4.dp))
                        Text(
                            "输入电脑的局域网 IP 或公网地址。",
                            style = MaterialTheme.typography.bodyMedium,
                            color = colors.textSecondary
                        )
                        Spacer(Modifier.height(16.dp))
                        ServerEditorForm(
                            initialProfile = initialDraft,
                            submitButtonText = "进入工作台",
                            onTestConnection = onTestConnection,
                            onSave = onSaveProfile
                        )
                    }
                }
            }

            Column(verticalArrangement = Arrangement.spacedBy(5.dp), modifier = Modifier.padding(horizontal = 6.dp)) {
                Text("首次使用局域网连接", style = MaterialTheme.typography.titleMedium, color = colors.textPrimary)
                Text(
                    "在可信局域网中，启动 ComfyUI 时加上 --listen 0.0.0.0。\n" +
                        "用 ipconfig 查看电脑的 IPv4 地址，填入上方地址栏，例如 http://192.168.1.105:8188。",
                    style = MaterialTheme.typography.bodyMedium,
                    color = colors.textSecondary
                )
            }
        }
    }
}

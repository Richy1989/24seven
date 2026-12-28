package org.hyperstarit.twentyfourseven.ui.accounts

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.draw.clip
import androidx.compose.ui.unit.dp
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
import org.hyperstarit.twentyfourseven.R
import org.hyperstarit.twentyfourseven.net.CertificateInfo
import org.hyperstarit.twentyfourseven.str

/**
 * Shows a certificate no authority vouches for, so the user can compare its fingerprint with the
 * one their server shows, and trust exactly that certificate for this account.
 */
@Composable
fun CertificateDialog(info: CertificateInfo, changed: Boolean, onTrust: () -> Unit, onCancel: () -> Unit) {
    val date = DateTimeFormatter.ofLocalizedDate(FormatStyle.MEDIUM).withZone(ZoneId.systemDefault())
    val c = org.hyperstarit.twentyfourseven.ui.theme.Brand.colors
    AlertDialog(
        onDismissRequest = onCancel,
        icon = { androidx.compose.material3.Icon(org.hyperstarit.twentyfourseven.ui.theme.Glyphs.shield, null, tint = if (changed) c.dangerInk else c.link) },
        title = { Text(if (changed) str(R.string.certificate_changed_title) else str(R.string.certificate_untrusted_title)) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(
                    if (changed) {
                        str(R.string.certificate_changed_text)
                    } else {
                        str(if (info.selfSigned) R.string.certificate_self_signed_text else R.string.certificate_untrusted_text)
                    },
                )
                Text(str(R.string.fingerprint), style = MaterialTheme.typography.labelMedium)
                Text(
                    info.fingerprint, style = org.hyperstarit.twentyfourseven.ui.theme.Brand.data, color = c.text,
                    modifier = androidx.compose.ui.Modifier.clip(androidx.compose.foundation.shape.RoundedCornerShape(10.dp))
                        .background(c.surface).padding(10.dp),
                )
                Text(str(R.string.issued_to, info.subject), style = MaterialTheme.typography.bodySmall)
                Text(str(R.string.issued_by, info.issuer), style = MaterialTheme.typography.bodySmall)
                Text(
                    str(R.string.valid_range, date.format(info.validFrom), date.format(info.validUntil)),
                    style = MaterialTheme.typography.bodySmall,
                )
            }
        },
        confirmButton = { org.hyperstarit.twentyfourseven.ui.theme.TextAction(str(R.string.trust_certificate), onTrust, color = if (changed) c.dangerInk else c.link) },
        dismissButton = { org.hyperstarit.twentyfourseven.ui.theme.TextAction(str(R.string.cancel), onCancel, color = c.textDim) },
    )
}

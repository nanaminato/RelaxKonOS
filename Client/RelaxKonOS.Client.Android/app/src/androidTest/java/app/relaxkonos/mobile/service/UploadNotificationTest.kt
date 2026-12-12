package app.relaxkonos.mobile.service

import android.app.Notification
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.data.UploadStage
import app.relaxkonos.mobile.data.UploadState
import org.junit.Assert.*
import org.junit.Test

class UploadNotificationTest {
    private val context get() = InstrumentationRegistry.getInstrumentation().targetContext
    private val sample = UploadState(
        "private-file.txt", UploadStage.Uploading, 20, 5, 100,
        uploadId = "private-upload", loginId = "private-login",
    )

    @Test fun onlyByteTransferShowsDeterminateProgressAndNoPrivateNames() {
        val cases = listOf(
            sample to null,
            sample.copy(resynchronising = true) to R.string.files_upload_reconciling,
            sample.copy(stage = UploadStage.Preparing) to R.string.files_upload_preparing,
            sample.copy(stage = UploadStage.Committing, confirmedBytes = 100) to R.string.files_upload_committing,
        )
        for ((state, label) in cases) {
            val notification = UploadForegroundService.buildNotification(context, state, 42)
            val extras = notification.extras
            assertEquals(context.getString(R.string.files_upload_channel), extras.getCharSequence(Notification.EXTRA_TITLE))
            assertFalse(extras.getCharSequence(Notification.EXTRA_TEXT).toString().contains("private"))
            assertEquals(label != null, extras.getBoolean(Notification.EXTRA_PROGRESS_INDETERMINATE))
            if (label != null) {
                assertEquals(context.getString(label), extras.getCharSequence(Notification.EXTRA_TEXT))
            } else {
                assertEquals(250, extras.getInt(Notification.EXTRA_PROGRESS))
                assertEquals(1000, extras.getInt(Notification.EXTRA_PROGRESS_MAX))
            }
            assertEquals(context.getString(R.string.common_cancel), notification.actions.single().title)
        }
    }

    @Test fun unknownLengthShowsBytesWithoutAPercentage() {
        val state = sample.copy(totalBytes = null)
        val extras = UploadForegroundService.buildNotification(context, state, 42).extras
        assertTrue(extras.getBoolean(Notification.EXTRA_PROGRESS_INDETERMINATE))
        assertEquals(android.text.format.Formatter.formatFileSize(context, state.displayedBytes),
            extras.getCharSequence(Notification.EXTRA_TEXT))
    }

    @Test fun cancellationRemainsBoundToTheOriginalUploadEvenWhenRequestCodesCollide() {
        fun action(lease: Long) = UploadForegroundService.buildNotification(context, sample, lease)
            .actions.single().actionIntent
        val original = action(42)
        assertEquals(original, action(42))
        assertNotEquals(original, action(43))
        assertNotEquals(original, action(42L + Int.MAX_VALUE))
    }
}

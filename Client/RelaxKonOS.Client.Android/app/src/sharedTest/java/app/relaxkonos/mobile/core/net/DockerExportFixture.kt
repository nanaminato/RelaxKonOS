package app.relaxkonos.mobile.core.net

import java.util.Base64
import java.util.zip.GZIPInputStream

// DockerImportArchive.Read(...).Payload from the synthetic DockerImportChecks image.
internal fun exportedImageFixture() = GZIPInputStream(Base64.getDecoder().decode(
    "H4sIAAAAAAAC/+3bT2vCMBgG8H6UkbOTJKbpH9hpeNpOY5chMtIm0YzaSlPHRPzuS6cw52UX7Rg8v0vgLS+h0Ce5vK3U1rS3" +
    "dNypNroWGkghvtbgbOXipHasJwnn0Q2NBrDx/avTQfYCAAAAAAAAAAAAAAAAAAAAAAAAALiAsqmtW4zffFNHfzP/GSZAZfJz" +
    "/pNRxjD/OYgdaTzJSeXqzQcZEdWWS9eZstu0JpTVSksRyoevhOQ7Mq3fST4jD9OXu6XT2tRkvh+Rtmk66/vn3XbdN1b9WLEP" +
    "ndpZ++q075v8UvFY5qmwNuMyYzajmaJxwbkwrIylKgqRSmEpK4RNzaRMY2FEKJZJoSzTEyu1jHnYcY/gXshK1c4a313zBPgt" +
    "/yHu5/kXE4n8D2G2I/fHcJOTuyAk98msm2e16JM7H5HHQ6BDiqvvPwZCEueIEADAv/QJM6PyRAA2AAA="
).inputStream()).use { it.readBytes() }

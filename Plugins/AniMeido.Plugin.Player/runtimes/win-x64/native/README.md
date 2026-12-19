# libmpv runtime

Player is disabled in the current release. To debug or package it locally, run
[`Tools/prepare-libmpv.ps1`](../../../../../Tools/prepare-libmpv.ps1) from the
repository root. The script pins the x64 build, download URL and checksum.

The loader accepts `libmpv-2.dll`, `mpv-2.dll`, or `mpv-1.dll`. Keep native binaries
out of Git. Review the third-party license terms before distributing the runtime.

# Third-party notices

## usb.ids

`next/src/Alyman.Core/Data/usb.ids.txt` is a trimmed copy (vendor and device names only) of the
USB ID list maintained at http://www.linux-usb.org/usb.ids by Stephen J. Gowdy and its contributors.
The list is distributed under either the GNU General Public License version 2 or later, or the
3-clause BSD license; ALYMAN uses it under the 3-clause BSD license below.

Copyright (c) the usb.ids maintainers and contributors. All rights reserved.

Redistribution and use in source and binary forms, with or without modification, are permitted
provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this list of conditions
   and the following disclaimer.
2. Redistributions in binary form must reproduce the above copyright notice, this list of
   conditions and the following disclaimer in the documentation and/or other materials provided
   with the distribution.
3. Neither the name of the copyright holder nor the names of its contributors may be used to
   endorse or promote products derived from this software without specific prior written
   permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND ANY EXPRESS OR
IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND
FITNESS FOR A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR
CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER
IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF
THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

## Downloaded at run time, not shipped with ALYMAN
- **7-Zip 26.07** (Igor Pavlov, GNU LGPL + unRAR restriction): `7zr.exe` and the x64 setup are fetched from the official release (`github.com/ip7z/7zip`, linked from 7-zip.org), pinned by SHA-256, and used only to open the Huawei / Honor installers. An installed 7-Zip is used first.
- **Dell, HP, Lenovo and ASUS driver packages** and the model lists they publish: fetched at run time from `downloads.dell.com`, `hpia.hpcloud.hp.com` / `ftp.hp.com`, `download.lenovo.com` and `rog.asus.com` / `dlcdnets.asus.com`, only for the PC the program runs on. Nothing of them is in this repository. The packages are never run; the program's own readers open them (ZIP, 7-Zip, cabinet, Inno Setup). The layout of Inno Setup's data was learned from the format facts documented by the innoextract project (zlib licence); no code of it is used.
- **HUAWEI HiSuite / HONOR Suite** drivers: fetched from the makers' own download servers on the technician's PC; only their WHQL-signed driver folder is used. Nothing of them is stored in this repository.
- **Android SDK Platform-Tools** (adb, fastboot; Google LLC, under the Android SDK terms at `developer.android.com/studio/terms`): the stable Windows archive is fetched from Google's own SDK repository (`dl.google.com/android/repository`) into `Tools\platform-tools` when missing, and refreshed weekly. Its size and SHA-1 must match Google's repository list, and `adb.exe` / `fastboot.exe` must be signed by Google LLC with a signature Windows trusts. Nothing of it is stored in this repository.
- **Microsoft Edge WebView2 Runtime** (Microsoft Corporation): only when it is missing, and only after the technician agrees, Microsoft's own Evergreen bootstrapper is fetched from `go.microsoft.com` and run silently; it must be signed by Microsoft Corporation with a signature Windows trusts.


﻿
# ==================================================================
#  BACKGROUND MODE  (MTP watcher started by the scheduled task)
# ==================================================================
if ($Watch) {
    . $Engine
    try { Start-MtpWatch } catch { }
    return
}


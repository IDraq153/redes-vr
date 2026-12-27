"""'show version' y 'show flash:' de un ISR 2911 de Packet Tracer (hito 6.4)."""
from ios_common.basic import uptime


def show_version(hostname, n_ports):
    return "\n".join([
        "Cisco IOS Software, C2900 Software (C2900-UNIVERSALK9-M), Version 15.1(4)M4, RELEASE SOFTWARE (fc2)",
        "Technical Support: http://www.cisco.com/techsupport",
        "Copyright (c) 1986-2012 by Cisco Systems, Inc.",
        "Compiled Thurs 5-Jan-12 15:41 by pt_team (REDES-VR: emulado con ios_router)",
        "",
        "ROM: System Bootstrap, Version 15.1(4)M4, RELEASE SOFTWARE (fc1)",
        "cisco2911 uptime is %s" % uptime(),
        "System returned to ROM by power-on",
        'System image file is "flash0:c2900-universalk9-mz.SPA.151-1.M4.bin"',
        "Last reload type: Normal Reload",
        "",
        "Cisco CISCO2911/K9 (revision 1.0) with 491520K/32768K bytes of memory.",
        "Processor board ID FTX152400KS",
        "%d Gigabit Ethernet interfaces" % n_ports,
        "DRAM configuration is 64 bits wide with parity disabled.",
        "255K bytes of non-volatile configuration memory.",
        "249856K bytes of ATA System CompactFlash 0 (Read/Write)",
        "",
        "License UDI:",
        "-------------------------------------------------",
        "Device#   PID                   SN",
        "-------------------------------------------------",
        "*0        CISCO2911/K9          FTX1524Z2Q0",
        "",
        "Configuration register is 0x2102",
    ])


def show_flash():
    return "\n".join([
        "Directory of flash0:/",
        "",
        "    3  -rw-    33591768          <no date>  c2900-universalk9-mz.SPA.151-1.M4.bin",
        "    2  -rw-       28282          <no date>  sigdef-category.xml",
        "    1  -rw-      227537          <no date>  sigdef-default.xml",
        "",
        "255744000 bytes total (221896413 bytes free)",
    ])

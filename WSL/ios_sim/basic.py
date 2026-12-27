"""Configuración básica del switch (hito 6.3b). Lo común a switch y router está en
ios_common/basic.py (hito 6.4); aquí quedan la SVI por defecto y show version/flash."""
from ios_common.basic import *          # noqa: F401,F403  (type7, secret5, pw_text, ...)
from ios_common.basic import default_basic as _common_basic, uptime


def default_basic():
    """Campos nuevos de la config (se mezclan con default_config en state.normalize)."""
    d = _common_basic()
    d["svis"] = {"1": {"ip": None, "mask": None, "shutdown": True, "description": ""}}
    return d


def show_version_3560(hostname):
    return "\n".join([
        "Cisco IOS Software, C3560 Software (C3560-IPSERVICESK9-M), Version 15.0(2)SE4, RELEASE SOFTWARE (fc1)",
        "Technical Support: http://www.cisco.com/techsupport",
        "Copyright (c) 1986-2013 by Cisco Systems, Inc.",
        "Compiled Wed 26-Jun-13 02:49 by mnguyen (REDES-VR: emulado con ios_sim)",
        "",
        "ROM: Bootstrap program is C3560 boot loader",
        "BOOTLDR: C3560 Boot Loader (C3560-HBOOT-M) Version 12.2(44)SE5, RELEASE SOFTWARE (fc1)",
        "",
        "%s uptime is %s" % (hostname, uptime()),
        "System returned to ROM by power-on",
        'System image file is "flash:c3560-ipservicesk9-mz.150-2.SE4.bin"',
        "",
        "cisco WS-C3560-24TS (PowerPC405) processor (revision P0) with 131072K bytes of memory.",
        "Processor board ID FDO1234X0AB",
        "Last reset from power-on",
        "1 Virtual Ethernet interface",
        "24 FastEthernet interfaces",
        "2 Gigabit Ethernet interfaces",
        "The password-recovery mechanism is enabled.",
        "",
        "512K bytes of flash-simulated non-volatile configuration memory.",
        "Base ethernet MAC Address       : 0001.4209.6B00",
        "Model number                    : WS-C3560-24TS-S",
        "System serial number            : FDO1234X0AB",
        "",
        "Switch Ports Model              SW Version            SW Image",
        "------ ----- -----              ----------            ----------",
        "*    1 26    WS-C3560-24TS      15.0(2)SE4            C3560-IPSERVICESK9-M",
        "",
        "Configuration register is 0xF",
    ])


def show_version(hostname, has_startup):
    return "\n".join([
        "Cisco IOS Software, C2960 Software (C2960-LANBASEK9-M), Version 15.0(2)SE4, RELEASE SOFTWARE (fc1)",
        "Technical Support: http://www.cisco.com/techsupport",
        "Copyright (c) 1986-2013 by Cisco Systems, Inc.",
        "Compiled Wed 26-Jun-13 02:49 by mnguyen (REDES-VR: emulado con ios_sim)",
        "",
        "ROM: Bootstrap program is C2960 boot loader",
        "BOOTLDR: C2960 Boot Loader (C2960-HBOOT-M) Version 12.2(25r)FX, RELEASE SOFTWARE (fc4)",
        "",
        "%s uptime is %s" % (hostname, uptime()),
        "System returned to ROM by power-on",
        'System image file is "flash:c2960-lanbasek9-mz.150-2.SE4.bin"',
        "",
        "cisco WS-C2960-24TT-L (PowerPC405) processor (revision B0) with 65536K bytes of memory.",
        "Processor board ID FOC1010X104",
        "Last reset from power-on",
        "1 Virtual Ethernet interface",
        "24 FastEthernet interfaces",
        "2 Gigabit Ethernet interfaces",
        "The password-recovery mechanism is enabled.",
        "",
        "64K bytes of flash-simulated non-volatile configuration memory.",
        "Base ethernet MAC Address       : 0001.4209.6B00",
        "Motherboard assembly number     : 73-10390-03",
        "Model number                    : WS-C2960-24TT-L",
        "System serial number            : FOC1010X104",
        "",
        "Switch Ports Model              SW Version            SW Image",
        "------ ----- -----              ----------            ----------",
        "*    1 26    WS-C2960-24TT-L    15.0(2)SE4            C2960-LANBASEK9-M",
        "",
        "Configuration register is 0xF" + ("" if has_startup else ""),
    ])


def show_flash():
    return "\n".join([
        "Directory of flash:/",
        "",
        "    1  -rw-     4670455          <no date>  c2960-lanbasek9-mz.150-2.SE4.bin",
        "    2  -rw-        1916          <no date>  vlan.dat",
        "",
        "64016384 bytes total (59343929 bytes free)",
    ])

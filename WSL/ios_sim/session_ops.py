"""Operación diaria (ambos modelos): ping, contadores, ARP, CDP, logging, SSH, etc."""
import re
import time

from ios_common import cdp, netsvc, probe
from ios_common import basic as CB
from . import basic as B
from . import l3 as L3
from . import show as S
from . import etherchannel as EC
from .interfaces import PORTS, long_name, port_to_dev, dev_to_port

INVALID = "% Invalid input detected at '^' marker."
LOG_RE = re.compile(r"^%[A-Z0-9_]+-\d-[A-Z0-9_]+:")
LOG_SIZE = 200
_COUNTERS = ("rx_packets", "rx_bytes", "tx_packets", "tx_bytes", "multicast", "rx_errors", "tx_errors",
             "rx_crc_errors", "rx_frame_errors", "rx_over_errors", "collisions", "carrier_changes", "tx_dropped")


class OpsMixin:
    def _init_ops(self):
        self.stats = {}                 # {"eth1": {...}} leído del contenedor
        self.stats_base = {}            # 'clear counters'
        self.neigh = []                 # [(ip, dev, mac)]
        self.log = []                   # líneas para 'show logging'
        self.terminal_length = None     # None = filas del cliente; la consola pagina (ios_common.pager)
        self.monitor = False
        self.ask_save_on_reload = False
        self.outbox = []                # mensajes pendientes para 'logging host'
        self.vty_table = {}             # {vty: (usuario, origen)} (lo llena console_server)
        self.link_provider = cdp.bridge_api_links
        self._job = None

    def _log(self, text):
        stamp = CB.show_clock(self.clock_offset).split(" UTC ")[0]
        for line in (text or "").split("\n"):
            if LOG_RE.match(line):
                self.log.append("%s: %s" % (stamp, line))
                if self.running.get("logging_hosts"):
                    self.outbox.append(netsvc.syslog_message(self.hostname, stamp, line))
        del self.log[:-LOG_SIZE]

    # --- datos en vivo ------------------------------------------------------------------
    def refresh_plan(self, line):
        """[(clave, argv)] que conviene leer del contenedor antes de ejecutar `line`."""
        words = line.split("|")[0].lower().split()
        if words[:1] == ["do"]:
            words = words[1:]
        if len(words) < 2 or len(words[0]) < 2 or not "show".startswith(words[0]):
            return []
        b = self.backend
        plan = [("links", b.links_command())]
        if EC.channels(self.running):
            plan.append(("ec", b.ec_status_command()))
        what = words[1]
        if what.startswith("mac"):
            plan.append(("fdb", b.fdb_command()))
        elif "port-security".startswith(what):
            plan.append(("fdb", b.fdb_command()))
            argv = self.psec_poll_argv()
            if argv:
                plan.append(("psec", argv))
        if "interfaces".startswith(what):
            plan.append(("stats", b.stats_command()))
        if what == "arp" or (what == "ip" and len(words) > 2 and "arp".startswith(words[2])):
            plan += [("stats", b.stats_command()), ("neigh", b.neigh_command())]   # MAC propias
        if what.startswith("sp"):
            plan.append(("stp", b.stp_read_command()))
        return plan

    def apply_refresh(self, key, output):
        """Entrega la salida (stdout) de un argv de refresh_plan. Devuelve avisos de consola."""
        if key == "ec":
            self.runtime.ec = EC.parse_status(output)
            self._ec_sync()
            return ""
        if key == "links":
            return self.sync_links(output)
        if key == "fdb":
            return self.update_mac_table(output)
        if key == "psec":
            return self.psec_poll_apply(output)
        if key == "stp":
            return self.update_stp(output)
        if key == "stats":
            self.stats = self.backend.parse_stats(output)
        elif key == "neigh":
            self.neigh = self.backend.parse_neigh(output)
        return ""

    def live_stats(self):
        out = {}
        for dev, st in self.stats.items():
            base = self.stats_base.get(dev, {})
            out[dev] = dict(st)
            for k in _COUNTERS:
                if k in st:
                    out[dev][k] = st[k] - base.get(k, 0) if st[k] >= base.get(k, 0) else st[k]
        return out

    # --- ping / traceroute ---------------------------------------------------------------
    def take_job(self):
        job, self._job = self._job, None
        return job

    def _has_ip(self):
        return any(i[2] for i in L3.l3_interfaces(self.running))

    def h_ping(self, a):
        ip = a["host"]
        if not CB.valid_ip(ip):
            return "% Unrecognized host or address, or protocol not running."
        if not self._has_ip():                     # sin IP propia no sale nada (no usar la gestión)
            return probe.ping_header(ip) + "\n.....\nSuccess rate is 0 percent (0/5)"
        self._job = probe.ping_job(ip)
        return probe.ping_header(ip)

    def h_traceroute(self, a):
        ip = a["host"]
        if not CB.valid_ip(ip):
            return "% Unrecognized host or address, or protocol not running."
        head = "Type escape sequence to abort.\nTracing the route to %s\n" % ip
        if not self._has_ip():
            return head + "  1   *  *  *"
        self._job = probe.trace_job(ip)
        return head

    # --- show -----------------------------------------------------------------------------
    def h_show_counters(self, a):
        live = self.live_stats()
        out = []
        for head, prefix in (("In", "rx"), ("Out", "tx")):
            out.append("")
            out.append("%-10s %15s %14s %14s %14s" % ("Port", head + "Octets", head + "UcastPkts",
                                                      head + "McastPkts", head + "BcastPkts"))
            for p in PORTS:
                st = live.get(port_to_dev(p), {})
                mc = st.get("multicast", 0) if prefix == "rx" else 0
                out.append("%-10s %15d %14d %14d %14d" % (p, st.get(prefix + "_bytes", 0),
                                                          max(st.get(prefix + "_packets", 0) - mc, 0), mc, 0))
        return "\n".join(out)

    def h_show_int_description(self, a):
        fmt = "%-30s %-14s %-8s %s"
        out = [fmt % ("Interface", "Status", "Protocol", "Description")]
        rows = []
        for vid in sorted(int(v) for v in self.running["svis"]):
            sv = self.running["svis"][str(vid)]
            st, proto = S.svi_state(self.running, self.runtime, vid)
            rows.append(("Vl%d" % vid, st, proto, sv["description"]))
        for p in PORTS:
            ifc = self.running["interfaces"][p]
            st = ("administratively down" if ifc["shutdown"] else "up" if self.runtime.port_up(self.running, p)
                  else "down")
            rows.append((p, st, "up" if st == "up" else "down", ifc["description"]))
        for name, st, proto, desc in rows:
            out.append((fmt % (name, st.replace("administratively", "admin"), proto, desc)).rstrip())
        return "\n".join(out)

    def h_show_vlan_id(self, a):
        vid = a["vid"]
        if str(vid) not in self.running["vlans"]:
            return "VLAN id %d not found in current VLAN database" % vid
        ports = [p for p, i in self.running["interfaces"].items()
                 if not i["routed"] and ((i["mode"] == "trunk" and self.runtime.port_up(self.running, p))
                                         or (i["mode"] != "trunk" and i["access_vlan"] == vid))]
        ports.sort(key=PORTS.index)
        return "\n".join(["", "%-4s %-32s %-9s %s" % ("VLAN", "Name", "Status", "Ports"),
                          "%s %s %s %s" % ("-" * 4, "-" * 32, "-" * 9, "-" * 31),
                          "%-4d %-32s %-9s %s" % (vid, self.running["vlans"][str(vid)]["name"][:32], "active",
                                                  ", ".join(ports))]).rstrip()

    def h_show_mac_addr(self, a):
        saved = self.runtime.macs
        self.runtime.macs = [e for e in saved if e["mac"] == a["mac"]]
        try:
            return S.show_mac_address_table(self.runtime)
        finally:
            self.runtime.macs = saved

    def h_show_mac_count(self, a):
        out = []
        for vid in sorted({e["vlan"] for e in self.runtime.macs}) or [1]:
            n = sum(1 for e in self.runtime.macs if e["vlan"] == vid)
            out += ["", "Mac Entries for Vlan %d:" % vid, "---------------------------",
                    "Dynamic Address Count  : %d" % n, "Static  Address Count  : 0",
                    "Total Mac Addresses    : %d" % n]
        return "\n".join(out)

    def h_show_mac_aging(self, a):
        return "Global Aging Time:  300\nVlan    Aging Time\n----    ----------"

    def h_show_arp(self, a):
        fmt = "%-9s %-16s %9s   %-15s %-6s %s"
        out = [fmt % ("Protocol", "Address", "Age (min)", "Hardware Addr", "Type", "Interface")]
        own = {}
        for name, dev, ip, _, _, _ in L3.l3_interfaces(self.running):
            own[dev] = L3.ios_name(name)
            if ip and (name in PORTS or S.svi_state(self.running, self.runtime, int(name[4:]))[1] == "up"):
                mac = self.stats.get(dev, {}).get("address") or "0001.4209.6b00"
                out.append(fmt % ("Internet", ip, "-", mac, "ARPA", L3.ios_name(name)))
        for ip, dev, mac in self.neigh:
            if dev in own:                          # nunca las entradas de la red de gestión
                out.append(fmt % ("Internet", ip, "0", mac, "ARPA", own[dev]))
        return "\n".join(out)

    def h_show_logging(self, a):
        return "\n".join(["Syslog logging: enabled (0 messages dropped, 0 messages rate-limited,",
                          "                0 flushes, 0 overruns, xml disabled, filtering disabled)", "",
                          "    Console logging: level debugging, %d messages logged" % len(self.log),
                          "    Monitor logging: level debugging, %s" % ("on" if self.monitor else "0 messages logged"),
                          "    Buffer logging:  level debugging, %d messages logged" % len(self.log)]
                         + ["        Logging to %s  (udp port 514, audit disabled, link up)" % h
                            for h in self.running.get("logging_hosts") or []] + ["",
                          "Log Buffer (4096 bytes):"] + self.log)

    def h_show_users(self, a):
        return netsvc.mark_users("\n".join(["    Line       User       Host(s)              Idle       Location",
                                            "*  0 con 0                idle                 00:00:00"]), self)

    # --- syslog y NTP (tráfico real desde el contenedor) ----------------------------------
    def _list_cfg(self, key, value, add):
        before = dict(self.running)
        current = [v for v in self.running.get(key) or [] if v != value]
        self.running[key] = current + ([value] if add else [])
        self._apply(before)

    def h_logging_host(self, a):
        if not CB.valid_ip(a["ip"]):
            return INVALID
        self._list_cfg("logging_hosts", a["ip"], True)
        return "%%SYS-6-LOGGINGHOST_STARTSTOP: Logging to host %s port 514 started - CLI initiated" % a["ip"]

    def h_no_logging_host(self, a):
        self._list_cfg("logging_hosts", a["ip"], False)

    def h_ntp_server(self, a):
        if not CB.valid_ip(a["ip"]):
            return INVALID
        self._list_cfg("ntp_servers", a["ip"], True)

    def h_no_ntp_server(self, a):
        self._list_cfg("ntp_servers", a["ip"], False)

    def _ntp_show(self, render):
        servers = list(self.running.get("ntp_servers") or [])
        if not servers:
            return "%NTP is not enabled."

        def fmt(out):
            found = netsvc.parse_ntp(out)
            best = next((found[h] for h in servers if h in found), None)
            if best:
                self.clock_offset = best[0]        # sincronizado: se anula 'clock set'
            return render(servers, found)
        if self.executor is None and self.store is None:
            return fmt("")
        self._job = {"kind": "show", "argv": netsvc.ntp_argv(servers), "timeout": 7 * len(servers) + 3,
                     "format": fmt}
        return ""

    def h_show_ntp_status(self, a):
        return self._ntp_show(netsvc.ntp_status)

    def h_show_ntp_associations(self, a):
        return self._ntp_show(netsvc.ntp_associations)

    def h_show_run_int(self, a):
        head = "interface Vlan%d" % a["svi"] if "svi" in a else "interface %s" % long_name(a["port"])
        lines = S.config_body(self.running).split("\n")
        if head not in lines:
            return " " * len(self.prompt) + "^\n" + INVALID
        i = lines.index(head)
        j = lines.index("!", i)
        block = "\n".join(lines[i:j] + ["end"])
        return "Building configuration...\n\nCurrent configuration : %d bytes\n!\n%s\n" % (len(block) + 1, block)

    # --- CDP ---------------------------------------------------------------------------------
    def cdp_info(self):
        cfg = self.running
        ips = [i[2] for i in L3.l3_interfaces(cfg) if i[2]]
        disabled = [port_to_dev(p) for p in PORTS
                    if cfg["interfaces"][p]["shutdown"] or not cfg["interfaces"][p]["cdp"]]
        l3 = self.model == "3560"
        return {"hostname": self.hostname, "platform": self.model, "capability": "R S" if l3 else "S",
                "ip": ips[0] if ips else None, "cdp_run": cfg["cdp_run"], "disabled": disabled,
                "version": "Cisco IOS Software, C%s Software, Version 15.0(2)SE4 (REDES-VR: emulado)" % self.model}

    def cdp_neighbors(self):
        state_dir = self.store.directory if self.store is not None else None
        found = cdp.neighbors(self.switch_id, self.link_provider(), state_dir)
        if state_dir is None:                    # sin almacén no hay anuncio propio
            mine = self.cdp_info()
            found = [e for e in found if mine["cdp_run"] and e["local_dev"] not in mine["disabled"]]
        return found

    def h_show_cdp(self, a):
        if not self.running["cdp_run"]:
            return "% CDP is not enabled"
        return ("Global CDP information:\n\tSending CDP packets every 60 seconds\n"
                "\tSending a holdtime value of 180 seconds\n\tSending CDPv2 advertisements is  enabled")

    def h_show_cdp_neighbors(self, a):
        if not self.running["cdp_run"]:
            return "% CDP is not enabled"
        return cdp.show_neighbors(self.cdp_neighbors())

    def h_show_cdp_detail(self, a):
        if not self.running["cdp_run"]:
            return "% CDP is not enabled"
        return cdp.show_neighbors_detail(self.cdp_neighbors())

    def h_cdp_run(self, a):
        self.running["cdp_run"] = True

    def h_no_cdp_run(self, a):
        self.running["cdp_run"] = False

    def h_cdp_enable(self, a):
        for _, ifc in self._ifcs():
            ifc["cdp"] = True

    def h_no_cdp_enable(self, a):
        for _, ifc in self._ifcs():
            ifc["cdp"] = False

    # --- speed / duplex (solo configuración: los cables son veth) --------------------------------
    def _set_if(self, key, value):
        if key == "speed" and value == "1000" and any(p.startswith("Fa") for p in self.ctx_ports):
            return " " * len(self.prompt) + "^\n" + INVALID
        for _, ifc in self._ifcs():
            ifc[key] = value

    def h_speed_10(self, a):
        return self._set_if("speed", "10")

    def h_speed_100(self, a):
        return self._set_if("speed", "100")

    def h_speed_1000(self, a):
        return self._set_if("speed", "1000")

    def h_speed_auto(self, a):
        return self._set_if("speed", "auto")

    def h_duplex_auto(self, a):
        return self._set_if("duplex", "auto")

    def h_duplex_full(self, a):
        return self._set_if("duplex", "full")

    def h_duplex_half(self, a):
        return self._set_if("duplex", "half")

    # --- exec -----------------------------------------------------------------------------------
    def h_terminal_length(self, a):
        self.terminal_length = a.get("n")
        return ""

    def h_term_monitor(self, a):
        self.monitor = True

    def h_term_no_monitor(self, a):
        self.monitor = False

    def h_dir(self, a):
        return self.flash_text()

    def h_clear_counters(self, a):
        def done(answer):
            if answer.lower() in ("", "y", "yes"):
                self.stats_base = {d: dict(s) for d, s in self.stats.items()}
                msg = "%CLEAR-5-COUNTERS: Clear counter on all interfaces by console"
                self._log(msg)
                return msg
            return ""
        return self._ask('Clear "show interface" counters on all interfaces [confirm]', done)

    def h_clear_arp(self, a):
        self.neigh = []
        self._emit([["ip", "-4", "neigh", "flush", "all"]])

    def h_clear_mac(self, a):
        self.runtime.macs = []
        self._emit([["ip", "link", "set", "dev", self.backend.bridge, "type", "bridge", "fdb_flush"]])

    # --- SSH (configuración; no hay servidor SSH en el switch) --------------------------------------
    def h_rsa_generate(self, a):
        if not self.running["domain_name"]:
            return "% Please define a domain-name first."
        if self.hostname == "Switch":
            return "% Please define a hostname other than Switch."
        name = "%s.%s" % (self.hostname, self.running["domain_name"])

        head = "The name for the keys will be: %s" % name

        def generate(bits):
            before = dict(self.running)
            self.running["ssh_bits"] = bits
            self._apply(before)
            msg = "%SSH-5-ENABLED: SSH 1.99 has been enabled"
            self._log(msg)
            return ("%% Generating %d bit RSA keys, keys will be non-exportable...[OK]\n%s" % (bits, msg))

        if "bits" in a:
            return head + "\n" + generate(a["bits"])

        def done(answer):
            bits = 512 if not answer else int(answer) if answer.isdigit() else 0
            if not 360 <= bits <= 4096:
                return "% A decimal number between 360 and 4096."
            return generate(bits)
        self._ask("How many bits in the modulus [512]: ", done)
        return ("The name for the keys will be: %s\n"
                "Choose the size of the key modulus in the range of 360 to 4096 for your\n"
                "  General Purpose Keys. Choosing a key modulus greater than 512 may take\n"
                "  a few minutes.\n" % name)

    def h_rsa_zeroize(self, a):
        self.running["ssh_bits"] = 0
        return "% All keys will be removed."

    def h_ssh_version(self, a):
        if a["v"] == 2 and self.running["ssh_bits"] < 768:
            return "Please create RSA keys (of at least 768 bits size) to enable SSH v2."
        self.running["ssh_version"] = a["v"]

    def h_no_ssh_version(self, a):
        self.running["ssh_version"] = None

    def h_show_ip_ssh(self, a):
        bits = self.running["ssh_bits"]
        if not bits:
            return ("SSH Disabled - version 1.99\n"
                    "%Please create RSA keys (of at least 768 bits size) to enable SSH v2.\n"
                    "Authentication timeout: 120 secs; Authentication retries: 3")
        return ("SSH Enabled - version %s\nAuthentication timeout: 120 secs; Authentication retries: 3"
                % ("2.0" if self.running["ssh_version"] == 2 else "1.99"))

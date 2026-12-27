"""Manejadores de capa 3 (Catalyst 3560): ip routing, rutas, puertos enrutados, helper."""
from . import basic as B
from . import l3 as L3
from .interfaces import PORTS, long_name, parse_iface_word

INVALID = "% Invalid input detected at '^' marker."
MSG_ENCAP_AUTO = ('Command rejected: An interface whose trunk encapsulation is "Auto" can not be '
                  'configured to "trunk" mode.')
# comandos que solo valen en puertos de switching
SWITCHPORT_HANDLERS = frozenset(
    "mode_access mode_trunk no_mode access_vlan no_access_vlan allowed_set allowed_add allowed_remove "
    "allowed_except allowed_all allowed_none native_vlan no_native_vlan psec no_psec psec_max no_psec_max "
    "psec_violation_protect psec_violation_restrict psec_violation_shutdown no_psec_violation psec_mac "
    "no_psec_mac psec_sticky psec_sticky_mac no_psec_sticky portfast no_portfast bpduguard no_bpduguard "
    "encap_dot1q no_encap channel_group_active channel_group_passive channel_group_on "
    "channel_group_desirable channel_group_auto".split())


class L3Mixin:
    def _check_address(self, ip, mask, name):
        """None si vale; texto de error de IOS si no. `name`: interfaz que se configura."""
        if not B.valid_ip(ip) or not B.valid_mask(mask):
            return "% Inconsistent address and mask" if B.valid_ip(ip) else INVALID
        net = L3.net_of(ip, mask)
        first = int(ip.split(".")[0])
        if first == 0 or first == 127 or first >= 224:
            return "Not a valid host address - %s" % ip
        if net.prefixlen < 31 and ip in (str(net.network_address), str(net.broadcast_address)):
            return "Bad mask /%d for address %s" % (net.prefixlen, ip)
        if self.model == "3560":
            for other, _, o_ip, o_mask, _, _ in L3.l3_interfaces(self.running):
                if other != name and o_ip and net.overlaps(L3.net_of(o_ip, o_mask)):
                    return "%% %s overlaps with %s" % (net.network_address, L3.ios_name(other))
        return None

    # --- global -----------------------------------------------------------------------
    def h_ip_routing(self, a):
        self.running["ip_routing"] = True

    def h_no_ip_routing(self, a):
        self.running["ip_routing"] = False

    def _route_args(self, a):
        if not B.valid_ip(a["net"]) or not B.valid_mask(a["mask"]):
            return None, "%Inconsistent address and mask"
        if str(L3.net_of(a["net"], a["mask"]).network_address) != a["net"]:
            return None, "%Inconsistent address and mask"
        nh = a.get("nh")
        if nh is not None and not B.valid_ip(nh):
            return None, INVALID
        return {"net": a["net"], "mask": a["mask"], "nh": nh, "iface": a.get("out"), "ad": a.get("ad", 1)}, None

    def h_ip_route(self, a):
        route, err = self._route_args(a)
        if err:
            return err
        if route["nh"] in [i[2] for i in L3.l3_interfaces(self.running)]:
            return "%Invalid next hop address (it's this router)"
        key = ("net", "mask", "nh", "iface")
        self.running["routes"] = [r for r in self.running["routes"]
                                  if [r[k] for k in key] != [route[k] for k in key]] + [route]

    def h_no_ip_route(self, a):
        route, err = self._route_args(a)
        if err:
            return err
        def match(r):
            return (r["net"] == route["net"] and r["mask"] == route["mask"]
                    and (route["nh"] is None or r["nh"] == route["nh"])
                    and (route["iface"] is None or r["iface"] == route["iface"]))
        left = [r for r in self.running["routes"] if not match(r)]
        if len(left) == len(self.running["routes"]):
            return "%No matching route to delete"
        self.running["routes"] = left

    # --- interfaz física ----------------------------------------------------------------
    def h_no_switchport(self, a):
        for p, ifc in self._ifcs():
            if not ifc["routed"]:
                ifc["routed"] = True
                self.runtime.err_disabled.pop(p, None)
                self.runtime.psec.pop(p, None)

    def h_switchport(self, a):
        for _, ifc in self._ifcs():
            if ifc["routed"]:
                ifc["routed"], ifc["ip"], ifc["mask"], ifc["helpers"] = False, None, None, []

    def h_encap_dot1q(self, a):
        for _, ifc in self._ifcs():
            ifc["encap"] = "dot1q"

    def h_no_encap(self, a):
        msgs = []
        for p, ifc in self._ifcs():
            if ifc["mode"] == "trunk":
                msgs.append("Command rejected: %s is in trunk mode." % long_name(p))
            else:
                ifc["encap"] = None
        return "\n".join(msgs)

    def _routed_only(self):
        if any(not ifc["routed"] for _, ifc in self._ifcs()):
            return " " * len(self.prompt) + "^\n" + INVALID
        return None

    def h_if_ip(self, a):
        err = self._routed_only()
        if err:
            return err
        if len(self.ctx_ports) > 1:
            return "% An IP address can't be assigned to a range of interfaces"
        port = self.ctx_ports[0]
        err = self._check_address(a["ip"], a["mask"], port)
        if err:
            return err
        self.running["interfaces"][port].update(ip=a["ip"], mask=a["mask"])

    def h_if_no_ip(self, a):
        err = self._routed_only()
        if err:
            return err
        for _, ifc in self._ifcs():
            ifc["ip"] = ifc["mask"] = None

    @staticmethod
    def _add_helper(obj, ip):
        if not B.valid_ip(ip):
            return INVALID
        if ip not in obj.setdefault("helpers", []):
            obj["helpers"].append(ip)

    @staticmethod
    def _del_helper(obj, ip):
        obj["helpers"] = [h for h in obj.get("helpers", []) if ip is not None and h != ip]

    def h_if_helper(self, a):
        err = self._routed_only()
        if err:
            return err
        for _, ifc in self._ifcs():
            err = self._add_helper(ifc, a["ip"])
        return err

    def h_if_no_helper(self, a):
        for _, ifc in self._ifcs():
            self._del_helper(ifc, a.get("ip"))

    def h_svi_helper(self, a):
        return self._add_helper(self._svi(), a["ip"])

    def h_svi_no_helper(self, a):
        self._del_helper(self._svi(), a.get("ip"))

    # --- show ---------------------------------------------------------------------------------
    def h_show_ip_route(self, a):
        return L3.show_ip_route(self.running, self.runtime)

    def h_show_ip_int(self, a):
        name = a.get("port") or ("Vlan%d" % a["svi"] if "svi" in a else None)
        return L3.show_ip_interface(self.running, self.runtime, name)

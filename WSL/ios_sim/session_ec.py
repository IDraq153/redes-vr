"""Manejadores de EtherChannel."""
from . import etherchannel as EC
from .interfaces import long_name
from .state import default_interface, clone

# comandos que no tienen sentido en un Port-channel
NOT_ON_PORTCHANNEL = frozenset(
    "channel_group_active channel_group_passive channel_group_on channel_group_desirable "
    "channel_group_auto no_channel_group no_switchport if_ip if_helper psec psec_max psec_mac psec_sticky "
    "psec_sticky_mac psec_violation_protect psec_violation_restrict psec_violation_shutdown".split())


class EtherChannelMixin:
    def _ec_sync(self):
        """El 'enlace' de un Port-channel = tiene algún miembro agrupado."""
        for name in EC.channels(self.running):
            self.runtime.links[name] = bool(EC.bundled(self.running, self.runtime, name))

    def h_interface_po(self, a):
        name = "Po%d" % a["po"]
        msg = ""
        if name not in self.running["interfaces"]:
            self.running["interfaces"][name] = default_interface()
            self.runtime.links[name] = False
            msg = "%%LINK-5-CHANGED: Interface %s, changed state to up" % long_name(name)
        self.ctx_ports = [name]
        self.mode = "config-if"
        return msg

    def h_no_interface_po(self, a):
        name = "Po%d" % a["po"]
        if self.running["interfaces"].pop(name, None) is None:
            return "% Invalid interface type and number"
        self.runtime.links.pop(name, None)
        for p in EC.members(self.running, a["po"]):
            self.running["interfaces"][p].update(channel_group=None, channel_mode=None)

    def h_channel_group(self, a):
        group, mode, msgs = a["group"], a["cmode"], []
        if group > (6 if self.model == "2960" else 48):
            return "% Invalid input detected at '^' marker."
        name = "Po%d" % group
        for p, ifc in self._ifcs():
            others = [m for m in EC.members(self.running, group) if m != p]
            if others and EC.protocol(self.running, group) != EC.PROTOCOL[mode]:
                msgs.append("Command rejected (%s, %s): the channel-group uses a different protocol."
                            % (long_name(name), long_name(p)))
                continue
            if name not in self.running["interfaces"]:
                po = default_interface()
                po.update({k: clone(ifc[k]) for k in EC.PROPAGATED})
                self.running["interfaces"][name] = po
                self.runtime.links[name] = False
                msgs.append("Creating a port-channel interface Port-channel %d" % group)
            ifc["channel_group"], ifc["channel_mode"] = group, mode
            self.runtime.psec.pop(p, None)
            if not EC.compatible(self.running, p):
                msgs.append("%%EC-5-CANNOT_BUNDLE2: %s is not compatible with %s and will be suspended"
                            % (p, name))
        return "\n".join(msgs)

    def h_channel_group_active(self, a):
        return self.h_channel_group(dict(a, cmode="active"))

    def h_channel_group_passive(self, a):
        return self.h_channel_group(dict(a, cmode="passive"))

    def h_channel_group_on(self, a):
        return self.h_channel_group(dict(a, cmode="on"))

    def h_channel_group_desirable(self, a):
        return self.h_channel_group(dict(a, cmode="desirable"))

    def h_channel_group_auto(self, a):
        return self.h_channel_group(dict(a, cmode="auto"))

    def h_no_channel_group(self, a):
        for _, ifc in self._ifcs():
            ifc["channel_group"] = ifc["channel_mode"] = None

    def _propagate(self, name, before):
        """Lo que se cambia en el Port-channel se copia a sus miembros (como IOS)."""
        po = self.running["interfaces"].get(name)
        if po is None:
            return
        for k in EC.PROPAGATED:
            if po[k] != before[k]:
                for p in EC.members(self.running, int(name[2:])):
                    self.running["interfaces"][p][k] = clone(po[k])

    def h_show_etherchannel(self, a):
        return EC.show_summary(self.running, self.runtime)

    def h_show_int_po(self, a):
        name = "Po%d" % a["po"]
        if name not in self.running["interfaces"]:
            return "% Invalid input detected at '^' marker."
        return EC.show_interface(self.running, self.runtime, name, self.live_stats())

    def h_show_int_po_switchport(self, a):
        name = "Po%d" % a["po"]
        if name not in self.running["interfaces"]:
            return "% Invalid input detected at '^' marker."
        return S.show_interfaces_switchport(self.running, self.runtime, name)


from . import show as S  # noqa: E402

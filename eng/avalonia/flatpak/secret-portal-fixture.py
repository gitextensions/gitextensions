#!/usr/bin/env python3
"""Answers xdg-desktop-portal's Secret backend interface with one fixed key per application.

parity-scaffolding: stands in for a desktop keyring in the confined credential smoke.
"""

import os
import sys

import gi

gi.require_version("Gio", "2.0")
gi.require_version("GLib", "2.0")
from gi.repository import Gio, GLib  # noqa: E402

BUS_NAME = "org.freedesktop.impl.portal.desktop.gitextensionstest"
INTERFACE = """
<node>
  <interface name="org.freedesktop.impl.portal.Secret">
    <method name="RetrieveSecret">
      <arg type="o" name="handle" direction="in"/>
      <arg type="s" name="app_id" direction="in"/>
      <arg type="h" name="fd" direction="in"/>
      <arg type="a{sv}" name="options" direction="in"/>
      <arg type="u" name="response" direction="out"/>
      <arg type="a{sv}" name="results" direction="out"/>
    </method>
    <property name="version" type="u" access="read"/>
  </interface>
</node>
"""


def main() -> int:
    log_path, key = sys.argv[1], sys.argv[2].encode()
    node = Gio.DBusNodeInfo.new_for_xml(INTERFACE)
    loop = GLib.MainLoop()

    def on_call(connection, sender, path, interface, method, parameters, invocation):
        _, app_id, fd_index, _ = parameters.unpack()
        fds = invocation.get_message().get_unix_fd_list()
        fd = fds.get(fd_index)
        try:
            os.write(fd, key + b"\0" + app_id.encode())
        finally:
            os.close(fd)
        with open(log_path, "a", encoding="utf-8") as log:
            log.write(f"RetrieveSecret app_id={app_id}\n")
        invocation.return_value(GLib.Variant("(ua{sv})", (0, {})))

    def on_property(connection, sender, path, interface, name):
        return GLib.Variant("u", 1)

    def on_bus(connection, name):
        connection.register_object("/org/freedesktop/portal/desktop", node.interfaces[0], on_call, on_property, None)

    Gio.bus_own_name(Gio.BusType.SESSION, BUS_NAME, Gio.BusNameOwnerFlags.NONE, on_bus,
                     lambda *_: open(log_path, "a").write("ready\n"), lambda *_: loop.quit())
    loop.run()
    return 0


if __name__ == "__main__":
    sys.exit(main())

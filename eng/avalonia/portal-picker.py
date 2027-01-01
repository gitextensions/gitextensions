#!/usr/bin/env python3
# parity-scaffolding: observe the GTK portal's actual location field on the isolated accessibility bus.
from pathlib import Path
import subprocess
import sys
import time

from gi.repository import Gio, GLib

accessible = 'org.a11y.atspi.Accessible'
root = '/org/a11y/atspi/accessible/root'
# AT-SPI StateType indices in the first word of Accessible.GetState.
enabled = 1 << 8
focused = 1 << 12
selected = 1 << 23


def call(bus, target, interface, method, args=None):
    return bus.call_sync(*target, interface, method, args, None, Gio.DBusCallFlags.NONE, 1000, None).unpack()[0]


session = Gio.bus_get_sync(Gio.BusType.SESSION)
address = call(session, ('org.a11y.Bus', '/org/a11y/bus'), 'org.a11y.Bus', 'GetAddress')
if sys.argv[1:] == ['--bus-address']:
    print(address)
    sys.exit(0)

title, selection = sys.argv[1:]
bus = Gio.DBusConnection.new_for_address_sync(
    address, Gio.DBusConnectionFlags.AUTHENTICATION_CLIENT | Gio.DBusConnectionFlags.MESSAGE_BUS_CONNECTION,
    None, None)


def wait_for(description, probe):
    deadline = time.monotonic() + 10
    last_error = None
    while time.monotonic() < deadline:
        try:
            result = probe()
            if result:
                return result
        except GLib.Error as error:
            # GTK replaces the header while opening the location entry.
            last_error = error
        time.sleep(0.05)
    sys.exit(f"error: {title!r} timed out waiting for {description} ({selection!r}). {last_error or ''}")


def name(node):
    return call(bus, node, 'org.freedesktop.DBus.Properties', 'Get', GLib.Variant('(ss)', (accessible, 'Name')))


def children(node):
    return call(bus, node, accessible, 'GetChildren')


def find_dialog():
    for app in children(('org.a11y.atspi.Registry', root)):
        try:
            if name(app) == 'xdg-desktop-portal-gtk':
                for window in children(app):
                    if name(window) == title:
                        return window
        except GLib.Error:
            # A portal backend can leave the registry while the next one is starting.
            continue


def find(node, role, matches):
    current = call(bus, node, accessible, 'GetRoleName')
    if current == role and matches(node):
        return node
    if current in ('list box', 'combo box') or (current == 'table' and role != 'table cell'):
        return None
    for child in children(node):
        found = find(child, role, matches)
        if found:
            return found


def has_state(node, flag):
    return call(bus, node, accessible, 'GetState')[0] & flag


def location_matches():
    text = call(bus, entry, 'org.a11y.atspi.Text', 'GetText', GLib.Variant('(ii)', (0, -1)))
    return has_state(entry, focused) and Path(text) == Path(selection)


def can_accept(node):
    return name(node) in ('Select', 'Save') and has_state(node, enabled)


def send(*args):
    subprocess.run(['xdotool', *args], check=True, timeout=10)


dialog = wait_for('the portal window', find_dialog)
send('key', 'ctrl+l')
entry = wait_for('location focus', lambda: find(dialog, 'text', lambda node: has_state(node, focused)))
send('type', '--clearmodifiers', selection)
wait_for('the typed location', location_matches)
print(f'{title}: location confirmed {selection}')
if Path(selection).is_dir():
    # GTK keeps the folder chooser open. Select the actual folder row before accepting it.
    folder = Path(selection).name
    wait_for('the folder row', lambda: find(dialog, 'table cell', lambda node: name(node) == folder))
    send('key', 'Down')
    wait_for('the selected folder', lambda: find(dialog, 'table cell',
                                                 lambda node: has_state(node, selected) and name(node) == folder))

# Return can dismiss the completion popup without accepting the dialog. Activate only this window's button.
button = wait_for('an enabled response', lambda: find(dialog, 'button', can_accept))
if not call(bus, button, 'org.a11y.atspi.Action', 'DoAction', GLib.Variant('(i)', (0,))):
    sys.exit(f"error: {title!r} rejected its accept action")

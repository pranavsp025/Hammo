import Clutter from 'gi://Clutter';
import Gio from 'gi://Gio';
import GLib from 'gi://GLib';
import Meta from 'gi://Meta';

import * as Main from 'resource:///org/gnome/shell/ui/main.js';
import {getPointerWatcher} from 'resource:///org/gnome/shell/ui/pointerWatcher.js';

const PULSE = 5;                   // seconds between looks at the processor, the clock and the mouse
const BUSY = 0.5, QUIET = 0.35;    // how much of the processor is in use when work starts and ends
const BREAK = 60 * 60, PAUSE = 3 * 60;         // seconds of work before a break, and how long a break is
const RUSH = 3500;                 // px per second
const REST = 8;                    // seconds without moving the mouse
const FLIPS = 3;                   // this many workspaces within 3 seconds

const PLAYER = 'org.mpris.MediaPlayer2', PROPERTIES = 'org.freedesktop.DBus.Properties';

/** Notices what goes on in the computer, and tells Hammo. Never looks at titles or texts. */
export class Senses {
    constructor(hammo) {
        this._hammo = hammo;
        this._scale = hammo._scale;
        this._stop = new Gio.Cancellable();
        this._signals = [];
        this._timers = new Set();
        this.music = false;
        this.busy = false;
        this.low = false;
        this.online = true;

        this._listenMusic();
        this._listenBattery();
        this._listenNetwork();
        this._listenNotifications();
        this._listenMouse();
        this._listenDesktop();

        this._workSince = this._pulsed = Date.now();
        this._pulse = GLib.timeout_add_seconds(GLib.PRIORITY_LOW, PULSE, () => {
            this._look();
            return GLib.SOURCE_CONTINUE;
        });
    }

    destroy() {
        this._stop.cancel();
        GLib.source_remove(this._pulse);
        for (const id of this._timers)
            GLib.source_remove(id);
        for (const [obj, id] of this._signals)
            obj.disconnect(id);
        for (const id of this._bus)
            Gio.DBus.session.signal_unsubscribe(id);
        for (const source of Main.messageTray.getSources())
            source.disconnectObject(this);
        this._mouse.remove();
    }

    _on(obj, signal, call) {
        this._signals.push([obj, obj.connect(signal, call)]);
    }

    _after(ms, call) {
        const id = GLib.timeout_add(GLib.PRIORITY_DEFAULT, ms, () => {
            this._timers.delete(id);
            call();
            return GLib.SOURCE_REMOVE;
        });
        this._timers.add(id);
        return id;
    }

    // ---- music: every player that shows up in GNOME's own media controls ----
    _listenMusic() {
        const bus = Gio.DBus.session, playing = this._playing = new Set();
        const set = (who, status) => {
            if (status === 'Playing')
                playing.add(who);
            else
                playing.delete(who);
            this.setMusic(playing.size > 0);
        };
        const ask = who => bus.call(who, '/org/mpris/MediaPlayer2', PROPERTIES, 'Get', new GLib.Variant('(ss)', [`${PLAYER}.Player`, 'PlaybackStatus']),
            null, Gio.DBusCallFlags.NO_AUTO_START, 2000, this._stop, (_, res) => {
                try {
                    set(who, bus.call_finish(res).recursiveUnpack()[0]);
                } catch {
                    // it is gone already, or has no such thing
                }
            });
        this._bus = [
            bus.signal_subscribe(null, PROPERTIES, 'PropertiesChanged', '/org/mpris/MediaPlayer2', `${PLAYER}.Player`, Gio.DBusSignalFlags.NONE, (_, who, _p, _i, _s, args) => {
                const status = args.get_child_value(1).lookup_value('PlaybackStatus', null);
                if (status)
                    set(who, status.unpack());
            }),
            bus.signal_subscribe('org.freedesktop.DBus', 'org.freedesktop.DBus', 'NameOwnerChanged', '/org/freedesktop/DBus', PLAYER, Gio.DBusSignalFlags.MATCH_ARG0_NAMESPACE, (_, _w, _p, _i, _s, args) => {
                const [, old, now] = args.deepUnpack();
                if (old)
                    set(old, '');
                if (now)
                    ask(now);
            }),
        ];
        bus.call('org.freedesktop.DBus', '/org/freedesktop/DBus', 'org.freedesktop.DBus', 'ListNames', null, null, Gio.DBusCallFlags.NONE, 2000, this._stop, (_, res) => {
            try {
                for (const name of bus.call_finish(res).deepUnpack()[0].filter(n => n.startsWith(`${PLAYER}.`))) {
                    bus.call('org.freedesktop.DBus', '/org/freedesktop/DBus', 'org.freedesktop.DBus', 'GetNameOwner', new GLib.Variant('(s)', [name]), null,
                        Gio.DBusCallFlags.NONE, 2000, this._stop, (_b, r) => {
                            try {
                                ask(bus.call_finish(r).deepUnpack()[0]);
                            } catch {
                                // gone already
                            }
                        });
                }
            } catch {
                // he was sent away
            }
        });
    }

    setMusic(music) {
        if (music === this.music)
            return;
        this.music = music;
        this._hammo.onMusic(music);
    }

    // ---- battery ----
    _listenBattery() {
        Gio.DBusProxy.new_for_bus(Gio.BusType.SYSTEM, Gio.DBusProxyFlags.NONE, null, 'org.freedesktop.UPower', '/org/freedesktop/UPower/devices/DisplayDevice',
            'org.freedesktop.UPower.Device', this._stop, (_, res) => {
                try {
                    const battery = Gio.DBusProxy.new_for_bus_finish(res);
                    const read = () => {
                        const get = name => battery.get_cached_property(name)?.unpack() ?? 0;
                        this.setBattery(get('State'), get('WarningLevel'), get('Percentage'));
                    };
                    this._on(battery, 'g-properties-changed', read);
                    read();
                } catch {
                    // no battery service
                }
            });
    }

    /** state: 1 charging, 2 on battery, 4 full. warning: 3 and up is low. */
    setBattery(state, warning, percent) {
        const low = state === 2 && (warning >= 3 || percent <= 15);
        if (low === this.low)
            return;
        this.low = low;
        this._hammo.onBattery(low, state === 1 || state === 4);
    }

    // ---- network ----
    _listenNetwork() {
        const net = Gio.NetworkMonitor.get_default();
        this.online = net.network_available;
        this._on(net, 'network-changed', () => {
            if (this._settling)
                return;
            this._settling = true;
            this._after(3000, () => {                  // it often comes and goes a few times
                this._settling = false;
                this.setOnline(net.network_available);
            });
        });
    }

    setOnline(online) {
        if (online === this.online)
            return;
        this.online = online;
        this._hammo.onOnline(online);
    }

    // ---- notifications ----
    _listenNotifications() {
        this._quiet = new Gio.Settings({schema_id: 'org.gnome.desktop.notifications'});
        const listen = source => source.connectObject('notification-added', () => {
            if (this._quiet.get_boolean('show-banners'))              // off in Do Not Disturb
                this._hammo.onNotification();
        }, this);
        Main.messageTray.getSources().forEach(listen);
        this._on(Main.messageTray, 'source-added', (_, source) => listen(source));
    }

    // ---- mouse ----
    _listenMouse() {
        const [x, y] = global.get_pointer();
        this._trail = [{x, y, at: GLib.get_monotonic_time() / 1e6}];
        this._rested = true;
        this._mouse = getPointerWatcher().addWatch(50, (px, py) => {
            const now = GLib.get_monotonic_time() / 1e6, to = {x: px, y: py, at: now};
            const last = this._trail.at(-1);
            last.at = Math.max(last.at, now - 0.1);              // if it lay still, it only left there just now
            this._trail = [...this._trail.filter(p => now - p.at < 0.25), to];
            this._rested = false;
            const start = this._trail[0];
            const fast = Math.hypot(px - start.x, py - start.y) / Math.max(0.05, now - start.at) > RUSH * this._scale;
            if (fast && !(global.get_pointer()[2] & Clutter.ModifierType.BUTTON1_MASK))
                this._hammo.onRush(start, to);
        });
    }

    // ---- windows and workspaces ----
    _listenDesktop() {
        this._on(global.display, 'window-created', (_, win) => {
            if (win.get_window_type() !== Meta.WindowType.NORMAL || win.get_transient_for())
                return;
            this._after(1200, () => this._hammo.onWindow(win));        // by then it is in its place
        });

        let flips = [];
        this._on(global.workspace_manager, 'active-workspace-changed', () => {
            const now = Date.now();
            flips = [...flips.filter(t => now - t < 3000), now];
            if (flips.length >= FLIPS) {
                flips = [];
                this._hammo.onWorkspaces();
            }
        });
    }

    // ---- every few seconds ----
    _look() {
        this.setLoad(this._load());

        const now = Date.now(), idle = this._hammo._monitor.get_idletime() / 1000;
        if (idle > PAUSE || now - this._pulsed > PAUSE * 1000)       // you took a break, or the computer slept
            this._workSince = now;
        this._pulsed = now;
        if (now - this._workSince > BREAK * 1000 && this._hammo.onBreak())
            this._workSince = now;

        const p = this._trail.at(-1);
        if (!this._rested && GLib.get_monotonic_time() / 1e6 - p.at > REST) {
            this._rested = true;
            this._hammo.onRest(p);
        }
    }

    /** How much of the processor was in use since the last look, 0 to 1. */
    _load() {
        const text = new TextDecoder().decode(GLib.file_get_contents('/proc/stat')[1]);
        const n = text.slice(0, text.indexOf('\n')).trim().split(/\s+/).slice(1, 9).map(Number);
        const all = n.reduce((a, b) => a + b, 0), idle = n[3] + n[4], was = this._stat ?? {all, idle};
        this._stat = {all, idle};
        return all > was.all ? 1 - (idle - was.idle) / (all - was.all) : 0;
    }

    setLoad(load) {
        const other = this.busy ? load < QUIET : load > BUSY;
        this._changed = other ? (this._changed ?? 0) + 1 : 0;
        if (this._changed < (this.busy ? 2 : 3))       // only when it lasts
            return;
        this._changed = 0;
        this.busy = !this.busy;
        this._hammo.onBusy(this.busy);
    }
}

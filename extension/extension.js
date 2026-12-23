import Clutter from 'gi://Clutter';
import Gio from 'gi://Gio';
import GLib from 'gi://GLib';
import Meta from 'gi://Meta';
import St from 'gi://St';

import {Extension} from 'resource:///org/gnome/shell/extensions/extension.js';
import * as Main from 'resource:///org/gnome/shell/ui/main.js';

import {Senses} from './senses.js';

const SIZE = 118;                  // of one frame on screen, px
const BODY = 34;                   // from his middle to his side
const SPEED = 48;                  // walking, px per second
const GRAVITY = 1800;              // px per second²
const TICK = 16;                   // ms between steps while he moves; standing still costs next to nothing
const STRIDE = 130;                // ms per walking frame

const AWAY = 2 * 60 * 1000;        // ms without any input before he goes to sleep
const OFTEN = {sleep: 0.1, eat: 0.14, music: 0.1, gym: 0.09, play: 0.1, confused: 0.05, climb: 0.1};    // how often he does these; otherwise he walks
const TREATS = ['eat', 'music', 'gym', 'play'];        // right-click, and right-click again
const HARD = 1300;                 // px per second: dropped faster than this, it hurts
// Seconds before the same thing makes him react again.
const COOL = {notification: 30, fright: 20, window: 15, workspaces: 20, rest: 120};
const POKES = 4;                   // this many quick clicks make him angry

// Which way the pictures look. Asleep he always lies with his head to the left, or the Zs would be mirrored.
const LOOKS = {idle: -1, walk: 1, jump: 1, climb: 1, eat: 1, sleep: 1, sleep3: -1, sleep4: -1};
// All other pictures look at you, and are never mirrored (nor are their question marks).

/** Things he does on the spot: [picture, ms]. */
const BREATHE = [['idle1', 1500], ['idle2', 450], ['idle1', 1300], ['idle2', 450]];
const WINK = [['idle1', 500], ['idle3', 800]];
const WIGGLE = [['idle4', 180], ['idle1', 140], ['idle4', 180], ['idle1', 140], ['idle4', 260]];
const BITE = [['eat2', 380], ['eat3', 420], ['eat2', 300], ['eat3', 650]];
const EAT = [['eat1', 900], ...BITE, ['eat1', 500], ...BITE, ['eat4', 1800]];
const DOZE_OFF = [['sleep1', 1400], ['sleep2', 2600]];
const SNOOZE = [['sleep3', 3800], ['sleep4', 4600]];
const WAKE = [['sleep1', 1000]];
const DANCE = [['music2', 380], ['music3', 380], ['music2', 380], ['music3', 380], ['music4', 420]];
const LIFT = [['gym1', 700], ['gym2', 650], ['gym3', 900], ['gym2', 350]];
const ROLL = [['play1', 700], ['play2', 700], ['play3', 1100], ['play2', 500]];
const ACTS = {
    eat: EAT,
    music: [['music1', 1400], ...DANCE, ...DANCE, ['music1', 900], ...DANCE, ['music4', 700]],
    gym: [['gym1', 900], ...LIFT, ...LIFT, ...LIFT, ['gym3', 500], ['gym4', 1800], ['gym1', 600]],
    play: [...ROLL, ...ROLL, ['play1', 500], ['play4', 2000]],
    confused: [['confused1', 1500], ['confused2', 1300], ['confused3', 2000], ['confused4', 1800]],
    angry: [['angry1', 1100], ['angry2', 300], ['angry3', 300], ['angry2', 300], ['angry3', 1300], ['angry4', 1800]],
};
const SURPRISE = [['surprise2', 900], ['surprise1', 700], ['surprise4', 1100]];
const LOST = ACTS.confused.slice(0, 3);          // without the light bulb
const CRY = [['cry1', 1000], ['cry2', 800], ['cry3', 700], ['cry2', 400], ['cry3', 900], ['cry1', 800], ['cry4', 1800]];

const rand = (a, b) => a + Math.random() * (b - a);

class Hammo {
    constructor(dir) {
        const scale = St.ThemeContext.get_for_stage(global.stage).scale_factor;
        this._size = SIZE * scale;
        this._scale = scale;
        this._timer = 0;
        this._signals = [];
        this._pokes = {count: 0, at: 0};
        this._last = {};                   // when he last reacted to what
        this._goal = null;                 // the window he is on his way to

        this.actor = new St.Widget({width: this._size, height: this._size});
        this.actor.set_pivot_point(0.5, 1);
        this._frames = {};
        for (const kind of ['idle', 'walk', 'eat', 'sleep', 'music', 'gym', 'play', 'surprise', 'cry', 'angry', 'confused', 'jump', 'climb']) {
            for (let i = 1; i <= 4; i++) {
                const icon = new St.Icon({gicon: Gio.icon_new_for_string(`${dir}/frames/${kind}_${i}.png`), icon_size: SIZE, opacity: 0});
                this.actor.add_child(icon);
                this._frames[`${kind}${i}`] = icon;
            }
        }
        this._heart = new St.Label({text: '♥', opacity: 0, x: this._size * 0.72, y: this._size * 0.02, style: 'font-size: 24px; color: #ff5c7a; text-shadow: 0 1px 3px rgba(0,0,0,.5);'});
        this.actor.add_child(this._heart);
        // only his body takes the pointer, so clicks next to him reach the window below
        this._hit = new St.Widget({reactive: true, track_hover: true, x: this._size * 0.2, y: this._size * 0.18, width: this._size * 0.6, height: this._size * 0.8});
        this.actor.add_child(this._hit);
        this._hit.connect('button-press-event', (_, e) => this._press(e));
        this._hit.connect('motion-event', (_, e) => this._motion(e));
        this._hit.connect('button-release-event', (_, e) => this._release(e.get_time()));
        Main.layoutManager.addTopChrome(this.actor, {trackFullscreen: true});    // out of the way of videos and games

        // x, y: his feet. on: the window he stands on, or null for the bottom of the screen
        this.x = 0;
        this.y = 0;
        this.vx = 0;
        this.vy = 0;
        this.face = 1;
        this._on = null;
        this._onSignals = [];
        this._watch(global.display, 'restacked');
        this._watch(global.workspace_manager, 'active-workspace-changed');
        this._watch(global.display, 'workareas-changed');

        // he sleeps while you are away, and wakes up when you are back
        this._away = false;
        this._monitor = global.backend.get_core_idle_monitor();
        this._awayWatch = this._monitor.add_idle_watch(AWAY, () => {
            this._away = true;
            this._backWatch = this._monitor.add_user_active_watch(() => {
                this._backWatch = 0;
                this._away = false;
                if (this._mode === 'sleep')
                    this._idle(WAKE);
            });
            if (this._standing() && this._mode !== 'sleep' && !this._senses.music && !this._senses.busy)
                this._sleep();
        });

        this._senses = new Senses(this);

        const area = this._area(Main.layoutManager.primaryMonitor?.x ?? 0);
        this.x = area.x + rand(0.2, 0.8) * area.width;
        this.y = area.y + 40;
        this._fall();
    }

    destroy() {
        this._senses.destroy();
        this._stop();
        this._leave();
        this._grab?.dismiss();
        this._grab = null;
        this._monitor.remove_watch(this._awayWatch);
        if (this._backWatch)
            this._monitor.remove_watch(this._backWatch);
        for (const [obj, id] of this._signals)
            obj.disconnect(id);
        this._signals = [];
        Main.layoutManager.removeChrome(this.actor);
        this.actor.destroy();
    }

    // ---- where he can stand ----
    /** The usable part of the monitor at x: without the top bar and the dock. */
    _area(x) {
        const all = Main.layoutManager.monitors;
        let i = all.findIndex(m => x >= m.x && x < m.x + m.width && this.y >= m.y && this.y <= m.y + m.height);
        if (i < 0)
            i = Main.layoutManager.primaryIndex;
        return Main.layoutManager.getWorkAreaForMonitor(Math.max(0, i));
    }

    /** Windows in view, front to back. */
    _windows() {
        const ws = global.workspace_manager.get_active_workspace();
        return global.get_window_actors().map(a => a.meta_window).reverse()
            .filter(w => w && !w.minimized && w.get_window_type() === Meta.WindowType.NORMAL && w.located_on_workspace(ws));
    }

    /** Can he stand on this window at x: is its top edge there, on screen and not behind another window? */
    _holds(win, windows = this._windows(), x = this.x) {
        const r = win.get_frame_rect(), area = this._area(this.x);
        if (x < r.x || x > r.x + r.width || r.y < area.y + this._size * 0.8 || r.y > area.y + area.height)
            return false;
        const at = windows.indexOf(win);
        return at >= 0 && !windows.slice(0, at).some(w => {
            const o = w.get_frame_rect();
            return x > o.x && x < o.x + o.width && r.y >= o.y && r.y < o.y + o.height;
        });
    }

    _watch(obj, signal) {
        this._signals.push([obj, obj.connect(signal, () => this._check())]);
    }

    _leave() {
        for (const id of this._onSignals)
            this._on.disconnect(id);
        this._onSignals = [];
        this._on = null;
    }

    _stand(win) {
        this._leave();
        this._on = win;
        this.vx = this.vy = 0;
        if (win) {
            this._offset = this.x - win.get_frame_rect().x;
            const ride = () => {
                this.x = win.get_frame_rect().x + this._offset;
                this._check();
            };
            this._onSignals = [
                win.connect('position-changed', ride),
                win.connect('size-changed', ride),
                win.connect('notify::minimized', () => this._check()),
                win.connect('unmanaging', () => this._fall(0, 'lost')),
            ];
        }
        this._check();
    }

    /** Is he on his feet (or asleep), rather than in the air, on a wall or in your hand? */
    _standing() {
        return !['fall', 'held', 'jump', 'climb'].includes(this._mode);
    }

    /** Something on the desktop changed: is he still standing on anything? */
    _check() {
        if (!this._standing())
            return;
        if (this._on) {
            if (!this._holds(this._on)) {
                this._fall(0, 'lost');
                return;
            }
            this.y = this._on.get_frame_rect().y;
        } else {
            const area = this._area(this.x), floor = area.y + area.height;
            if (this.y < floor - 1) {
                this._fall(0, 'lost');
                return;
            }
            this.y = floor;
            this.x = Math.max(area.x + BODY * this._scale, Math.min(area.x + area.width - BODY * this._scale, this.x));
        }
        this._place();
    }

    // ---- drawing ----
    /** picture: such as 'idle1'. */
    _show(picture) {
        const next = this._frames[picture];
        if (next !== this._shown) {
            if (this._shown)
                this._shown.opacity = 0;
            next.opacity = 255;
            this._shown = next;
        }
        this._picture = picture;
        const looks = LOOKS[picture] ?? LOOKS[picture.slice(0, -1)];
        this.actor.scale_x = looks ? looks * this.face : 1;
    }

    _place() {
        this.actor.set_position(Math.round(this.x - this._size / 2), Math.round(this.y - this._size + this._scale));
    }

    // ---- what he is doing ----
    _stop() {
        if (this._timer)
            GLib.source_remove(this._timer);
        this._timer = 0;
    }

    /** Calls step(seconds) until it returns false. */
    _run(step) {
        this._stop();
        let last = GLib.get_monotonic_time();
        this._timer = GLib.timeout_add(GLib.PRIORITY_DEFAULT, TICK, () => {
            const now = GLib.get_monotonic_time(), id = this._timer;
            const more = step(Math.min(0.05, (now - last) / 1e6));
            last = now;
            if (this._timer !== id)            // he started something else, and this timer is already gone
                return GLib.SOURCE_REMOVE;
            if (!more)
                this._timer = 0;
            return more ? GLib.SOURCE_CONTINUE : GLib.SOURCE_REMOVE;
        });
    }

    /** Shows pictures one after the other, then calls then. */
    _play(mode, steps, then) {
        this._mode = mode;
        this._stop();
        const queue = [...steps];
        const next = () => {
            this._timer = 0;
            const step = queue.shift();
            if (step) {
                this._show(step[0]);
                this._timer = GLib.timeout_add(GLib.PRIORITY_DEFAULT, step[1], next);
            } else {
                then();
            }
            return GLib.SOURCE_REMOVE;
        };
        next();
    }

    _idle(first = []) {
        const steps = [...first, ...BREATHE];
        if (this._night() && Math.random() < 0.4)
            steps.push(...WAKE, ...BREATHE);
        for (let n = Math.floor(rand(0, 3)); n > 0; n--)
            steps.push(...(Math.random() < 0.5 ? WINK : WIGGLE), ...BREATHE);
        this._play('idle', steps, () => this._next());
    }

    /** Late enough that you should be in bed. */
    _night() {
        const hour = new Date().getHours();
        return hour >= 23 || hour < 5;
    }

    /** What to do now? What goes on in the computer comes first, then his own ideas. */
    _next() {
        const s = this._senses;
        if (s.busy && Math.random() < 0.85)
            this._act('gym');
        else if (s.music && Math.random() < 0.85)
            this._act('music');
        else if (this._away)
            this._sleep();
        else if (s.low && Math.random() < 0.5)
            this._idle(CRY);
        else if (!s.online && Math.random() < 0.3)
            this._idle(LOST);
        else
            this._whim();
    }

    _whim() {
        const often = {...OFTEN, sleep: OFTEN.sleep * (this._night() ? 3 : 1)};
        let mood = Math.random();
        const act = Object.keys(often).find(name => (mood -= often[name]) < 0);
        const windows = act === 'climb' ? this._windows().filter(w => this._way(w)) : [];
        if (windows.length)
            this._visit(windows[Math.floor(Math.random() * windows.length)]);
        else if (act === 'sleep')
            this._sleep();
        else if (act && act !== 'climb')
            this._act(act);
        else
            this._walk();
    }

    /** name: one of ACTS. */
    _act(name) {
        const more = () => (name === 'music' && this._senses.music) || (name === 'gym' && this._senses.busy);
        this._play(name, ACTS[name], () => more() ? this._next() : this._idle());
    }

    /** A nap of half a minute or so, or until you are back. */
    _sleep() {
        this.face = -1;
        let rounds = Math.round(rand(2, 5));
        const snooze = () => {
            if (this._away || rounds-- > 0)
                this._play('sleep', SNOOZE, snooze);
            else
                this._idle(WAKE);
        };
        this._play('sleep', DOZE_OFF, snooze);
    }

    _walk() {
        this._mode = 'walk';
        if (Math.random() < 0.5)
            this.face = -this.face;
        let left = rand(2, 8), t = 0;
        this._run(dt => {
            t += dt;
            left -= dt;
            this.x += this.face * SPEED * this._scale * dt;
            this._show(`walk${Math.floor(t * 1000 / STRIDE) % 4 + 1}`);
            const r = this._on ? this._on.get_frame_rect() : this._area(this.x), side = BODY * this._scale;
            if ((this.face > 0 && this.x > r.x + r.width - side) || (this.face < 0 && this.x < r.x + side)) {
                if (this._on && Math.random() < 0.3) {              // off the edge of the window
                    this.x = this.face > 0 ? r.x + r.width + side : r.x - side;
                    this._fall(this.face * 60 * this._scale);
                    return false;
                }
                this.face = -this.face;
            }
            if (this._on)
                this._offset = this.x - r.x;
            this._place();
            if (left > 0)
                return true;
            this._idle();
            return false;
        });
    }

    /** why: 'lost' when what he stood on is gone, 'dropped' when you let go of him. */
    _fall(vx = 0, why = '') {
        this._mode = 'fall';
        if (why)
            this._goal = null;
        this._why = why;
        this._leave();
        this.vx = vx;
        this.vy = 0;
        this._drop();
    }

    /** In the air: until he meets a window's top edge or the bottom of the screen. */
    _drop() {
        const windows = this._windows();
        this._run(dt => {
            const area = this._area(this.x), side = BODY * this._scale, before = this.y;
            this.vy = Math.min(this.vy + GRAVITY * this._scale * dt, 1500 * this._scale);
            this.x = Math.max(area.x + side, Math.min(area.x + area.width - side, this.x + this.vx * dt));
            this.y += this.vy * dt;
            this._show(this._why === 'lost' ? 'surprise3' : 'walk3');          // paws out
            const floor = area.y + area.height;
            const win = this.vy > 0 ? windows.find(w => {
                const top = w.get_frame_rect().y;
                return top >= before - 1 && top <= this.y && this._holds(w);
            }) : null;
            if (!win && this.y < floor) {
                this._place();
                return true;
            }
            this.y = win ? win.get_frame_rect().y : floor;
            const hurt = this._why === 'dropped' && this.vy > HARD * this._scale;
            this._idle([['idle2', 350], ...(hurt ? CRY : this._why === 'lost' ? SURPRISE : [])]);
            this._stand(win ?? null);
            const later = this._later;
            this._later = null;
            if (later)
                later();
            else if (this._goal && this._standing())
                this._pursue();
            return false;
        });
    }

    // ---- jumping and climbing ----
    /** Where to climb up to this window: {wall, top, face}, all for his feet, or null if he can't get there. */
    _way(win) {
        const windows = this._windows();
        if (win === this._on || !windows.includes(win))
            return null;
        const r = win.get_frame_rect(), area = this._area(this.x), side = BODY * this._scale, reach = this._size * 0.3;
        return [
            {wall: r.x - reach, top: r.x + side, face: 1},
            {wall: r.x + r.width + reach, top: r.x + r.width - side, face: -1},
        ].filter(w => r.width > side * 2 && w.wall >= area.x + side && w.wall <= area.x + area.width - side && this._holds(win, windows, w.top))
            .sort((a, b) => Math.abs(a.wall - this.x) - Math.abs(b.wall - this.x))[0] ?? null;
    }

    _visit(win) {
        this._goal = {win, tries: 0};
        this._pursue();
    }

    _pursue() {
        const {win} = this._goal, start = this._way(win), side = BODY * this._scale;
        const giveUp = () => {
            this._goal = null;
            this._idle();
        };
        if (!start || this._goal.tries++ > 3) {
            giveUp();
            return;
        }
        const g = this._on ? this._on.get_frame_rect() : this._area(this.x);
        this._walkTo(Math.max(g.x + side, Math.min(g.x + g.width - side, start.wall)), () => {
            const way = this._way(win);
            if (!way) {
                giveUp();
                return;
            }
            const r = win.get_frame_rect(), size = this._size, dir = Math.sign(way.wall - this.x);
            if (this._on && Math.abs(way.wall - this.x) > size * 2.5) {        // too far to jump: get down first
                const on = this._on.get_frame_rect();
                this.x = dir > 0 ? on.x + on.width + side : on.x - side;
                this._fall(dir * 40 * this._scale);
            } else if (this.y - r.y < size * 1.4) {
                this._jump(way.top, r.y, () => this._arrive(win));
            } else {
                const y = Math.max(r.y + size * 0.6, Math.min(this.y - size * 0.6, r.y + r.height));
                this._jump(way.wall, y, () => this._climb(win, way));
            }
        });
    }

    /** Along the ground he is on, a bit faster than usual. */
    _walkTo(x, then) {
        this._mode = 'walk';
        const from = this._on ? this._on.get_frame_rect().x : 0, goal = x - from;       // the window may move under him
        let t = 0;
        this._run(dt => {
            const base = this._on ? this._on.get_frame_rect().x : 0, left = base + goal - this.x;
            const step = SPEED * 2.2 * this._scale * dt;
            t += dt;
            if (Math.abs(left) > step) {
                this.face = Math.sign(left);
                this.x += this.face * step;
                this._show(`walk${Math.floor(t * 2000 / STRIDE) % 4 + 1}`);
            } else {
                this.x = base + goal;
            }
            if (this._on)
                this._offset = this.x - base;
            this._place();
            if (Math.abs(left) > step)
                return true;
            then();
            return false;
        });
    }

    /** Crouches, then flies in an arc to x, y. */
    _jump(x, y, then) {
        if (Math.abs(x - this.x) > 1)
            this.face = Math.sign(x - this.x);
        this._play('jump', [['jump1', 240]], () => {
            this._leave();
            this._arc(x, y, ['jump2', 'jump3'], then);
        });
    }

    _arc(x, y, [up, down], then) {
        const x0 = this.x, y0 = this.y, high = this._size * 0.4;
        const time = Math.max(0.35, Math.min(0.8, Math.hypot(x - x0, y - y0) / (this._size * 5)));
        let t = 0;
        this._run(dt => {
            t = Math.min(1, t + dt / time);
            this.x = x0 + (x - x0) * t;
            this.y = y0 + (y - y0) * t - high * 4 * t * (1 - t);
            this._show(t < 0.55 ? up : down);
            this._place();
            if (t < 1)
                return true;
            then();
            return false;
        });
    }

    /** Up the side of a window, and onto it. */
    _climb(win, way) {
        this._mode = 'climb';
        this.face = way.face;
        let below = this.y - win.get_frame_rect().y, t = 0;
        this._run(dt => {
            const now = this._way(win);
            if (!now) {                                                         // closed, minimised or covered
                this._fall(0, 'lost');
                return false;
            }
            const r = win.get_frame_rect(), left = way.face > 0;
            t += dt;
            below -= this._size * 0.6 * dt;
            this.x = left ? r.x - this._size * 0.3 : r.x + r.width + this._size * 0.3;
            this.y = r.y + below;
            this._show(`climb${Math.floor(t / 0.17) % 4 + 1}`);
            this._place();
            if (below > this._size * 0.3)
                return true;
            const side = BODY * this._scale;
            this._mode = 'jump';
            this._arc(left ? r.x + side : r.x + r.width - side, r.y, ['jump2', 'jump3'], () => this._arrive(win));
            return false;
        });
    }

    _arrive(win) {
        this._goal = null;
        if (!this._windows().includes(win) || !this._holds(win)) {
            this._fall(0, 'lost');
            return;
        }
        this._idle([['jump4', 500], ...WIGGLE]);
        this._stand(win);
    }

    /** Jumps on the spot, in fright. */
    _startle() {
        this._mode = 'jump';
        const base = this.y, on = this._on;
        let t = 0;
        this._run(dt => {
            t = Math.min(1, t + dt / 0.4);
            this.y = (on ? on.get_frame_rect().y : base) - this._size * 0.35 * 4 * t * (1 - t);
            this._show('surprise3');
            this._place();
            if (t < 1)
                return true;
            this._idle(SURPRISE);
            this._check();
            return false;
        });
    }

    // ---- what goes on in the computer (see senses.js) ----
    /** Does this now, unless you are busy with something fullscreen, away, or he did it just before. */
    _react(name, how) {
        const now = GLib.get_monotonic_time() / 1e6;
        if (this._away || this._held || Main.layoutManager.monitors.some(m => m.inFullscreen) || now - (this._last[name] ?? -1e9) < (COOL[name] ?? 0))
            return false;
        if (!this._standing()) {
            if (this._mode === 'fall')
                this._later = () => this._react(name, how);
            return false;
        }
        this._last[name] = now;
        this._goal = null;
        how();
        return true;
    }

    onMusic(playing) {
        if (playing)
            this._react('music', () => this._act('music'));
        else if (this._mode === 'music')
            this._idle();
    }

    onBusy(busy) {
        if (busy)
            this._react('busy', () => this._act('gym'));
        else if (this._mode === 'gym')
            this._idle([['gym4', 1800]]);
    }

    onBattery(low, charging) {
        if (low)
            this._react('battery', () => this._idle(CRY));
        else if (charging)
            this._react('charger', () => this._act('eat'));
    }

    onOnline(online) {
        this._react('online', () => this._idle(online ? [['confused4', 2200], ...WIGGLE] : LOST));
    }

    onNotification() {
        this._react('notification', () => this._startle());
    }

    onWorkspaces() {
        this._react('workspaces', () => this._act('confused'));
    }

    /** You have been at it for an hour. True if he told you so. */
    onBreak() {
        return this._react('break', () => this._act('play'));
    }

    onWindow(win) {
        if (this._way(win))
            this._react('window', () => this._visit(win));
    }

    /** The mouse moved fast from one point to another. */
    onRush(from, to) {
        const near = p => Math.hypot(p.x - this.x, p.y - (this.y - this._size * 0.4));
        if (near(to) < this._size * 0.9 && near(from) > this._size * 2.5)
            this._react('fright', () => this._startle());
    }

    /** The mouse has not moved for a while: he lies down next to it, if it is close to the ground he is on. */
    onRest(p) {
        const g = this._on ? this._on.get_frame_rect() : this._area(this.x), side = BODY * this._scale, size = this._size;
        if (!['idle', 'walk'].includes(this._mode) || this._goal || this._senses.music || this._senses.busy ||
            Math.abs(p.x - this.x) > size * 5 || p.y < this.y - size * 1.5 || p.y > this.y + size * 0.5 || p.x < g.x || p.x > g.x + g.width)
            return;
        const beside = p.x + (this.x < p.x ? -1 : 1) * size * 0.5;
        this._react('rest', () => this._walkTo(Math.max(g.x + side, Math.min(g.x + g.width - side, beside)), () => this._sleep()));
    }

    // ---- you ----
    _press(event) {
        if (event.get_button() === Clutter.BUTTON_SECONDARY && this._standing()) {
            this._act(TREATS[(TREATS.indexOf(this._mode) + 1) % TREATS.length]);       // a cookie first
            return Clutter.EVENT_STOP;
        }
        if (event.get_button() !== Clutter.BUTTON_PRIMARY)
            return Clutter.EVENT_PROPAGATE;
        const [x, y] = event.get_coords();
        this._held = {x, y, dx: this.x - x, dy: this.y - y, moved: false, vx: 0, at: event.get_time()};
        this._grab = global.stage.grab(this._hit);
        return Clutter.EVENT_STOP;
    }

    _motion(event) {
        const h = this._held;
        if (!h)
            return Clutter.EVENT_PROPAGATE;
        const [x, y] = event.get_coords(), t = event.get_time();
        if (!h.moved && Math.hypot(x - h.x, y - h.y) < 6 * this._scale)
            return Clutter.EVENT_STOP;
        if (!h.moved) {
            h.moved = true;
            this._mode = 'held';
            this._stop();
            this._leave();
            this._show('walk3');
        }
        const dt = Math.max(1, t - h.at) / 1000;
        h.vx = h.vx * 0.6 + (x - h.x) / dt * 0.4;
        Object.assign(h, {x, y, at: t});
        this.x = x + h.dx;
        this.y = y + h.dy;
        this._place();
        return Clutter.EVENT_STOP;
    }

    _release(time) {
        const h = this._held;
        if (!h)
            return Clutter.EVENT_PROPAGATE;
        this._held = null;
        this._grab?.dismiss();
        this._grab = null;
        if (h.moved) {
            if (time - h.at > 100)             // held still first: not a throw
                h.vx = 0;
            const fast = 900 * this._scale;
            this._fall(Math.max(-fast, Math.min(fast, h.vx)), 'dropped');
        } else if (this._standing()) {
            this._pet();
        }
        return Clutter.EVENT_STOP;
    }

    /** A click: he winks, and a heart floats up. If he was asleep, he yawns first. Too many clicks make him angry. */
    _pet() {
        if (this._mode === 'angry')
            return;
        const now = GLib.get_monotonic_time() / 1000, p = this._pokes;
        p.count = now - p.at < 700 ? p.count + 1 : 1;
        p.at = now;
        if (p.count >= POKES) {
            p.count = 0;
            this._act('angry');
            return;
        }
        this._idle([...(this._picture.startsWith('sleep') ? WAKE : []), ['idle3', 900], ...WIGGLE]);
        const heart = this._heart;
        heart.remove_all_transitions();
        heart.set({opacity: 255, translation_y: 0});
        heart.ease({
            translation_y: -34 * this._scale,
            opacity: 0,
            duration: 1200,
            mode: Clutter.AnimationMode.EASE_OUT_QUAD,
        });
    }
}

export default class HammoExtension extends Extension {
    enable() {
        this._hammo = new Hammo(this.path);
    }

    disable() {
        this._hammo?.destroy();
        this._hammo = null;
    }
}

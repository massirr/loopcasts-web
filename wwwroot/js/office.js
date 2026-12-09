// #105/#129: Admin › Office, a live swimlane board. Polls the page's State JSON every few seconds while the tab is
// visible, draws the board in 3D with three.js (vendored in wwwroot/lib/three) and keeps the table under it in sync.
// The table is the accessible version (keyboard, screen readers); phones and reduced motion only get the table (CSS
// hides the stage, so three.js isn't even downloaded). All data goes into the page as text (textContent), never as HTML.
const root = document.getElementById('office');
const stage = document.getElementById('office-stage');
const labelsBox = document.getElementById('office-labels');
const list = document.getElementById('office-list');
const panel = document.getElementById('office-panel');
const updated = document.getElementById('office-updated');
const POLL_MS = 4000;
const IDLE_MS = 15 * 60 * 1000;   // a forgotten tab stops asking (Azure F1 CPU minutes, and the login doesn't stay alive)

// loopcasts-ui colours, one per department (never the course-level colours); a neutral tone for Approvals
const COLOR = {
    support: '#1f5f8b', content: '#f2c230', marketing: '#b7791f', finance: '#2f8a5b', approvals: '#5a6573', it: '#17202a',
};
const WORDS = { running: 'working', failing: 'failed on its last run', paused: 'paused', idle: 'idle' };

let state = null, listSig = '', panelSig = '', selected = null, timer = null, scene3d = null, starting3d = null;
let ended = false, lastActive = Date.now();

// #145: approving happens on Admin › Approvals, often in this same tab. Coming back loads the page fresh, so this tab
// keeps the board it last drew (sessionStorage: this tab only) and draws that first: the arm then carries what changed
// meanwhile. Older than the idle pause: start from today's board as it is. Only what the 3D board needs is kept (no
// agent instructions or logs), only while the 3D board shows, and another login's board in this tab is removed.
const SAVED = `loopcasts-office-board:${root.dataset.viewer}`;   // per login (a shared computer)
const saved = (() => {
    try {
        for (const k of Object.keys(sessionStorage)) if (k.startsWith('loopcasts-office-board:') && k !== SAVED) sessionStorage.removeItem(k);
        const s = JSON.parse(sessionStorage.getItem(SAVED));
        return s && Date.now() - s.at < IDLE_MS ? s.state : null;
    } catch { return null; }
})();
const save = s => {
    const board = { columns: s.columns, lanes: s.lanes, agents: s.agents.map(({ key, state, lastRunAt }) => ({ key, state, lastRunAt })) };
    try { sessionStorage.setItem(SAVED, JSON.stringify({ at: Date.now(), state: board })); } catch { /* full or blocked: no carry after a reload */ }
};
const sameKeys = (a, b) => a.map(x => x.key).join() === b.map(x => x.key).join();

const el = (tag, props = {}, ...kids) => {
    const e = Object.assign(document.createElement(tag), props);
    e.append(...kids.filter(k => k !== null && k !== undefined && k !== false));
    return e;
};
const plural = (n, one, many) => `${n} ${n === 1 ? one : many}`;
const and = xs => xs.length < 2 ? xs.join('') : `${xs.slice(0, -1).join(', ')} and ${xs.at(-1)}`;
const firstName = name => name.split(' ')[0];
// #134: a person as initials (loopcasts-ui person chip, like Pages/Shared/_PersonChip): "Marieke De Smet" → MD
const chip = name => {
    const c = el('span', { className: 'chip chip-sm', title: name,
        textContent: name.split(' ').filter(Boolean).slice(0, 2).map(w => w[0].toUpperCase()).join('') });
    c.setAttribute('aria-hidden', 'true');   // the name is written next to it
    return c;
};
// how long something waits, in words that change at most once an hour (aria-live: no announcement every minute)
const ago = iso => {
    const m = (Date.now() - Date.parse(iso)) / 60000;
    return m < 60 ? 'under an hour' : m < 48 * 60 ? `${Math.floor(m / 60)} h` : `${Math.floor(m / 1440)} days`;
};
const forWhom = people => people.length ? ` for ${and(people)}` : '';   // nobody in charge (all access off): no "for ."
// a card that waits for a person: for whom; other open work (a new ticket): only how long it is open
const waitText = (lane, c) => c.column === 'waiting' ? `Waits ${ago(c.since)}${forWhom(lane.people)}.` : `Open for ${ago(c.since)}.`;
const ages = cards => cards.filter(c => c.since).map(c => ago(c.since));   // redraw exactly when a waiting time's text changes
const time = iso => new Date(iso).toLocaleString('en-GB', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' });
// #146 (Admins only: the server sends no people to others): online now (seen in the last 5 minutes, the server
// decides) or the time they were last seen. A time, not "3 min ago": the words only change when someone comes or goes
// (no redraw or announcement every minute). The 3D row label is narrow: "online", "seen 14:05", "seen 08/12".
// #160: a person who works as an AI agent: "checking in" while it asks every minute, else its last check-in.
const presence = name => state?.people?.find(x => x.name === name);
const seenWords = (name, short = false) => {
    const p = presence(name);
    if (!p || (!p.online && !p.lastSeen)) return '';
    if (p.online) return p.agent ? 'checking in' : short ? 'online' : 'online now';
    const at = new Date(p.lastSeen), today = at.toDateString() === new Date().toDateString();
    const hm = at.toLocaleTimeString('en-GB', { hour: '2-digit', minute: '2-digit' });
    return short ? `${p.agent ? 'in' : 'seen'} ${today ? hm : at.toLocaleDateString('en-GB', { day: '2-digit', month: '2-digit' })}`
        : `${p.agent ? 'last check-in' : 'last seen'} ${today ? hm : time(p.lastSeen)}`;
};
// a person: chip (green ring when online), name, and "(online now)" / "(last seen 14:05)" as text for everyone
const person = (name, shown = name, short = false) => {
    const c = chip(name), words = seenWords(name, short);
    if (presence(name)?.online) c.classList.add('chip-online');
    return [c, ' ', shown, words && el('span', { className: 'seen', textContent: ` (${words})` })];
};
const seenSig = names => names.map(n => `${n}:${seenWords(n)}`).join('|');

// ---------- data ----------
async function poll() {
    if (Date.now() - lastActive > IDLE_MS) {
        stop();
        updated.textContent = 'Paused after 15 minutes without activity. Click anywhere or press a key to go on.';
        return;
    }
    try {
        const r = await fetch(root.dataset.state, { headers: { Accept: 'application/json' }, redirect: 'manual' });
        if (r.type === 'opaqueredirect') {   // logged out (or access taken away): stop asking
            ended = true;
            stop();
            updated.textContent = 'Your session ended. Log in again to see the office live.';
            return;
        }
        if (!r.ok) throw new Error(String(r.status));
        const prev = state;
        state = await r.json();
        renderList();
        renderPanel();
        // the stage shows (wide screen, motion allowed): load three.js now, not before, so the list never waits for it
        if (!starting3d && getComputedStyle(stage).display !== 'none')
            starting3d = start3d(state).then(s => {
                scene3d = s;
                // #145: a board saved before a deploy (other rows or columns) or one that fails to draw: today's as it is
                const from = saved && sameKeys(saved.lanes, state.lanes) && sameKeys(saved.columns, state.columns) ? saved : null;
                try { s?.update(null, from ?? state); if (from) s?.update(from, state); } catch { s?.update(null, state); }
            })
                .catch(() => { stage.hidden = true; })   // no three.js, no WebGL or a first draw that fails: the table stays
                .finally(() => document.getElementById('office-loading')?.remove());
        if (starting3d && !stage.hidden) save(state);   // only the 3D board carries cards; the table needs no "before"
        scene3d?.update(prev, state);
        updated.textContent = `Updated at ${new Date().toLocaleTimeString('en-GB')}. Refreshes every few seconds.`;
    } catch {
        updated.textContent = 'Could not update just now. Trying again…';
    }
}
function start() {
    if (timer || ended || document.hidden) return;   // no requests from a hidden tab
    lastActive = Date.now();
    poll();
    timer = setInterval(poll, POLL_MS);
}
function stop() { clearInterval(timer); timer = null; }
document.addEventListener('visibilitychange', () => (document.hidden ? stop() : start()));
for (const type of ['pointerdown', 'keydown']) addEventListener(type, () => { lastActive = Date.now(); start(); });
start();

// ---------- the list (the accessible version) and the side panel ----------
// #129: the board as a table: a row per department (its agents' lights in the row header), a column per stage.
const linkButton = (text, kind, key) => {
    const b = el('button', { type: 'button', className: 'linkish', textContent: text, onclick: () => select(kind, key) });
    Object.assign(b.dataset, { kind, key });   // dataset itself is read-only: fill it, don't replace it
    return b;
};
const stateText = a => el('span', { className: `state-${a.state}`, textContent: WORDS[a.state] ?? a.state });
const light = a => el('span', { className: `status state-${a.state}`, textContent: WORDS[a.state] ?? a.state });
const cardId = (lane, card) => `${lane.key}/${card.key}`;   // a key is unique within its row
const pageName = link => link.split('?')[0].split('/').pop();   // "/Admin/Ticket?id=3" → "Ticket"
const columnName = key => state.columns.find(c => c.key === key)?.name ?? key;

// rebuild a box; a button focused inside it gets the focus back (keyboard users don't lose their place)
function keepFocus(box, kids) {
    const a = document.activeElement, focused = box.contains(a) && a.dataset.key ? { ...a.dataset } : null;
    box.replaceChildren(...kids);
    if (focused) box.querySelector(`[data-kind="${focused.kind}"][data-key="${CSS.escape(focused.key)}"]`)?.focus();
}

function renderList() {
    const sig = JSON.stringify([state.columns, state.lanes, ages(state.lanes.flatMap(l => l.cards)),
        seenSig(state.lanes.flatMap(l => l.people))]);
    if (sig === listSig) return;   // unchanged: keep the DOM (and the keyboard focus) as it is
    listSig = sig;
    const head = el('tr', {}, el('th', { scope: 'col', textContent: 'Department' }),
        ...state.columns.map(c => el('th', { scope: 'col', textContent: c.name })));
    const rows = state.lanes.map(lane => {
        const key = el('span', { className: 'key' });
        key.style.background = COLOR[lane.key];
        return el('tr', {},
            el('th', { scope: 'row' }, key, linkButton(lane.name, 'lane', lane.key),
                lane.people.length > 0 && el('p', { className: 'board-people small' },
                    ...lane.people.flatMap((n, i) => [i ? ', ' : '', ...person(n)])),
                lane.agents.length > 0 && el('ul', { className: 'board-lights' },
                    ...lane.agents.map(a => el('li', {}, linkButton(a.name, 'agent', a.key), ' ', light(a))))),
            ...state.columns.map(col => {
                const cards = lane.cards.filter(c => c.column === col.key), more = lane.more[col.key] ?? 0;
                const cell = el('td', {});
                cell.dataset.col = col.name;   // the column's name above the cell on phones (CSS)
                if (cards.length) cell.append(el('ul', {}, ...cards.map(c => el('li', { className: 'board-card' },
                    el('span', {}, c.failed && el('strong', { className: 'state-failing', textContent: 'Failed: ' }),
                        linkButton(c.label, 'card', cardId(lane, c))),
                    el('span', { className: 'small', textContent: c.detail }),
                    c.since && el('span', { className: 'small' }, late(c), waitText(lane, c))))));
                if (more) cell.append(el('p', { className: 'small muted board-more', textContent: `${more} more` }));
                return cell;
            }));
    });
    keepFocus(list, [el('div', { className: 'table-scroll' },
        el('table', { className: 'table table-dense board' }, el('thead', {}, head), el('tbody', {}, ...rows)))]);
}

const late = c => c.late && el('strong', { className: 'state-failing', textContent: 'Late. ' });

function select(kind, key) {
    selected = { kind, key };
    panelSig = '';
    renderPanel();
}

function find() {
    if (selected.kind === 'agent') return state.agents.find(a => a.key === selected.key);
    if (selected.kind === 'lane') return state.lanes.find(l => l.key === selected.key);
    const [laneKey, ...rest] = selected.key.split('/'), lane = state.lanes.find(l => l.key === laneKey);
    const card = lane?.cards.find(c => c.key === rest.join('/'));
    return card && { lane, card };
}

function renderPanel() {
    if (!selected || !state) return;
    const thing = find();
    const sig = JSON.stringify([selected, thing, ages(thing?.card ? [thing.card] : []),   // only what this panel shows
        selected.kind === 'lane' ? seenSig(thing?.people ?? []) : '']);
    if (sig === panelSig) return;   // aria-live: only announce real changes
    panelSig = sig;
    const kids = !thing ? [el('p', { textContent: 'This is no longer on the board.' })]
        : selected.kind === 'lane' ? lanePanel(thing) : selected.kind === 'agent' ? agentPanel(thing) : cardPanel(thing);
    keepFocus(panel, [el('h2', { id: 'panel-title', className: 'small muted', textContent: 'Details' }), ...kids.filter(Boolean)]);
}

function lanePanel(lane) {
    const counts = state.columns.map(c => [c, lane.cards.filter(x => x.column === c.key).length + (lane.more[c.key] ?? 0)])
        .filter(([, n]) => n > 0).map(([c, n]) => `${c.name}: ${n}`);
    return [
        el('h3', { textContent: lane.name }),
        lane.people.length > 0 && el('p', {}, 'In charge: ', ...lane.people.flatMap((n, i) => [i ? ', ' : '', ...person(n)]), '.'),
        el('p', { textContent: counts.length ? counts.join(', ') : 'Nothing open, nothing done today.' }),
        lane.agents.length > 0 && el('ul', {}, ...lane.agents.map(a => el('li', {}, linkButton(a.name, 'agent', a.key), ': ', stateText(a)))),
        lane.link && el('p', {}, el('a', { href: lane.link, textContent: `Open ${pageName(lane.link)}` })),
    ];
}

function cardPanel({ lane, card }) {
    return [
        el('h3', { textContent: card.label }),
        el('p', {}, card.failed && el('strong', { className: 'state-failing', textContent: 'Failed. ' }),
            `${columnName(card.column)} in ${lane.name}.`),
        el('p', { textContent: card.detail }),
        card.since && el('p', {}, late(card), card.column === 'waiting'
            ? `Waiting since ${time(card.since)} (${ago(card.since)})${forWhom(lane.people)}.` : `Open since ${time(card.since)} (${ago(card.since)}).`,
            card.late ? ' More than a day: it is on the Admin dashboard too.' : ''),
        el('p', {}, card.link ? el('a', { href: card.link, textContent: `Open ${pageName(card.link)}` }) : linkButton(lane.name, 'lane', lane.key)),
    ];
}

function agentPanel(a) {
    const approvals = state.lanes.find(l => l.key === 'approvals')?.link;
    return [
        el('h3', { textContent: a.name }),
        el('p', {}, stateText(a), '. Works for ', chip(a.owner), ` ${a.owner}.`),
        a.state === 'running' && a.link && el('p', {}, el('strong', { textContent: 'Now: ' }), a.now ?? 'starting…'),
        el('p', { textContent: `${plural(a.pending, 'proposal', 'proposals')} waiting for approval.` }),
        a.lastLog?.length > 0 && el('p', { className: 'small muted', textContent: 'What its last run did:' }),
        a.lastLog?.length > 0 && el('ul', { className: 'small' }, ...a.lastLog.map(line => el('li', { textContent: line }))),
        a.instructions && el('p', { className: 'small', textContent: `Instructions: ${a.instructions}` }),
        a.runs.length > 0 && el('ul', { className: 'small' }, ...a.runs.map(r => el('li', { textContent: `${time(r.at)}: ${r.result}` }))),
        el('p', {}, a.link && el('a', { href: a.link, textContent: 'Open Agents' }), a.link && approvals && ' ',
            approvals && el('a', { href: approvals, textContent: 'Open Approvals' })),
    ];
}

// ---------- the 3D board (#129) ----------
// A board on a table, seen from the front and above: a row per department (its name and a light per agent on the
// left), a column per stage, each card a thin box with a short HTML label. Board units; y is up, the board's top is 0.
const HW = 3.8, CW = 2.9, RH = 1.9, TITLE = 0.9;      // header width, column width, row depth, the column titles' strip
const CARD = [1.3, 0.2, 0.34];                         // a card: width, thickness (#134: thick enough to read as a block), depth
const LIGHT = { running: '#2f8a5b', failing: '#c0392b', paused: '#d4d9d2', idle: '#9aa59a' };
// #129 step 4: the robot arm stands on a wing at the board's right edge. Behind the board its elbow (up to 8 high to reach
// the front row) would double the stage's height; beside it, the elbow stays within the board's height on screen.
const L1 = 7.2, L2 = 6.6, GRIP = 0.86, LIFT = 1.2;   // upper arm, forearm, wrist to a gripped card's bottom, carry height
const QUEUE = 4;                                       // more moves at once (a long pause): the rest just slide
const REVIEW_FIRST = 6, REVIEW_EVERY = 60, REVIEW_HOLD = 3.5;   // #134: seconds; the first look soon after the page opens
const FLASH = 1.2;                                      // #136: seconds an agent's light pulses after a run
const short = name => name.replace(/ agent$/, '');

async function start3d(first) {
    // fails (offline, blocked): the caller hides the stage and the table stays
    const THREE = await import('/lib/three/three.module.js');
    let renderer;
    try { renderer = new THREE.WebGLRenderer({ antialias: true, alpha: true }); }
    catch { stage.hidden = true; return null; }                     // no WebGL: the table stays
    renderer.setPixelRatio(Math.min(devicePixelRatio, 2));
    renderer.shadowMap.enabled = true;   // soft shadows (PCF + radius, r187): what shows that cards and the arm stand on the board
    stage.prepend(renderer.domElement);

    const rows = first.lanes.map(l => l.key), cols = first.columns.map(c => c.key);
    const W = HW + cols.length * CW, X0 = -W / 2, XC = X0 + HW, Z0 = -rows.length * RH / 2;
    const rowZ = key => Z0 + rows.indexOf(key) * RH;   // a row's back edge
    const colX = key => XC + cols.indexOf(key) * CW;   // a column's left edge

    const scene = new THREE.Scene();
    scene.add(new THREE.HemisphereLight(0xffffff, 0xb8bfb5, 2.2));
    const sun = new THREE.DirectionalLight(0xffffff, 1.3);
    sun.position.set(-4, 14, 6);
    sun.castShadow = true;
    sun.shadow.mapSize.set(2048, 2048);
    Object.assign(sun.shadow.camera, { left: -12, right: 12, top: 12, bottom: -12, near: 1, far: 40 });
    sun.shadow.radius = 3;
    scene.add(sun, sun.target);
    // #134: perspective (the back row smaller than the front: the board reads as 3D), from the front, UP degrees above
    // (turned, the rows slope and read worse); resize() finds where to stand so everything fits
    const camera = new THREE.PerspectiveCamera(22, 1, 0.5, 400);   // a long lens: depth shows, the back rows stay readable
    const UP = 54 * Math.PI / 180, view = new THREE.Vector3(0, Math.sin(UP), Math.cos(UP));

    // one material per colour and one geometry per size, shared: redrawing never makes new GPU buffers
    const materials = {}, boxes = {};
    const mat = color => (materials[color] ??= new THREE.MeshLambertMaterial({ color }));
    const box = (w, h, d, color, x, y, z) => {
        const m = new THREE.Mesh(boxes[`${w} ${h} ${d}`] ??= new THREE.BoxGeometry(w, h, d), mat(color));
        m.position.set(x, y, z);
        return m;
    };
    const labels = new Set();
    const label = (className, pos, follow) => {
        const l = { e: el('div', { className: `lbl ${className}` }), pos, follow };
        labelsBox.append(l.e);
        labels.add(l);
        return l;
    };
    const drop = l => { l.e.remove(); labels.delete(l); };
    const pickable = [];   // what a click can hit: cells (a row), cards, lights (an agent)
    const people = {};     // a row's people label
    const tag = (o, kind, key) => { o.userData = { kind, key }; pickable.push(o); return o; };

    // the table top, a white cell per row and stage (Waiting for a human in the sign colour), the titles
    const D = rows.length * RH + TITLE;
    const floor = box(W + 0.4, 0.3, D + 0.4, '#d4d9d2', 0, -0.15, Z0 - TITLE + D / 2);
    floor.receiveShadow = true;
    scene.add(floor);
    for (const lane of first.lanes) {
        const z = rowZ(lane.key) + RH / 2;
        const cells = [tag(box(HW - 0.08, 0.02, RH - 0.08, '#f6f7f4', X0 + HW / 2, 0.01, z), 'lane', lane.key),
            box(0.14, 0.03, RH - 0.08, COLOR[lane.key], X0 + 0.11, 0.015, z),
            ...cols.map(col => tag(box(CW - 0.08, 0.02, RH - 0.08, col === 'waiting' ? '#f7ecc4' : '#eef1ec', colX(col) + CW / 2, 0.01, z), 'lane', lane.key))];
        cells.forEach(c => { c.receiveShadow = true; });
        scene.add(...cells);
        label('lbl-lane', new THREE.Vector3(X0 + 0.35, 0.02, rowZ(lane.key) + 0.3)).e.textContent = lane.name;
        people[lane.key] = label('lbl-people', new THREE.Vector3(X0 + 0.35, 0.02, rowZ(lane.key) + 0.66));   // #134: who is in charge
    }
    for (const col of first.columns) label('lbl-col', new THREE.Vector3(colX(col.key) + CW / 2, 0.02, Z0 - 0.12)).e.textContent = col.name;

    // a light per agent in its row's header, its name and state word beside it
    const lights = {};
    const makeLight = (lane, i, key) => {
        const z = rowZ(lane) + 1.05 + i * 0.42;   // under the row's name and its people
        const mesh = tag(box(0.26, 0.26, 0.26, LIGHT.idle, X0 + 0.5, 0.13, z), 'agent', key);
        mesh.castShadow = true;
        scene.add(mesh);
        return { mesh, label: label('lbl-agent', new THREE.Vector3(X0 + 0.8, 0.02, z + 0.05)) };
    };

    // cards: two per line, four lines a cell (the server sends at most 8; the rest is "N more")
    const cards = new Map(), more = {};
    const slot = (lane, col, i) => new THREE.Vector3(colX(col) + CW / 2 + (i % 2 ? 0.68 : -0.68), 0.02, rowZ(lane) + 0.28 + Math.floor(i / 2) * 0.4);
    const makeCard = (lane, id, at) => {
        const group = tag(new THREE.Group(), 'card', id);
        const body = box(...CARD, '#ffffff', 0, CARD[1] / 2, 0);
        body.castShadow = true;
        group.add(body, box(0.1, CARD[1] + 0.004, CARD[2], COLOR[lane], -CARD[0] / 2 + 0.06, CARD[1] / 2, 0));
        group.position.copy(at);
        group.scale.setScalar(0.01);   // pops in
        scene.add(group);
        return { id, group, body, target: at.clone(), label: label('lbl-card', null, group), look: '' };
    };

    function update(prev, next) {
        for (const lane of next.lanes) {
            const p = people[lane.key], sig = seenSig(lane.people);
            if (p && p.sig !== sig) {   // only when it changes (a new colleague, an offboarding, someone comes or goes)
                p.sig = sig;
                // the table lists them all; #146: with presence (an Admin) the label has room for one, whoever is online first
                const shown = !state?.people?.length ? lane.people.slice(0, 2)
                    : [...lane.people].sort((a, b) => (presence(b)?.online ? 1 : 0) - (presence(a)?.online ? 1 : 0)).slice(0, 1);
                const rest = lane.people.length - shown.length;
                p.e.replaceChildren(...shown.flatMap((n, i) => [i ? ' ' : '', ...person(n, firstName(n), true)]), rest > 0 ? ` +${rest}` : '');
            }
        }
        // #136: a run takes milliseconds, a poll comes every 4 s: an agent that started a run since the last poll (or
        // was working then) and is idle now "just ran". Its light flashes until the next poll.
        const before = new Map((prev?.agents ?? []).map(a => [a.key, a]));
        const ran = new Set(!prev ? [] : next.agents.filter(a => a.state === 'idle' && a.lastRunAt
            && (a.lastRunAt !== before.get(a.key)?.lastRunAt || before.get(a.key)?.state === 'running')).map(a => a.key));
        for (const lane of next.lanes)
            lane.agents.forEach((a, i) => {
                const l = lights[a.key] ??= makeLight(lane.key, i, a.key), just = ran.has(a.key);
                l.state = a.state;
                l.flash = just ? FLASH : 0;
                l.mesh.material = mat(just ? LIGHT.running : LIGHT[a.state] ?? LIGHT.idle);
                l.label.e.className = `lbl lbl-agent state-${just ? 'running' : a.state}`;
                l.label.e.textContent = `${short(a.name)}: ${just ? 'just ran' : WORDS[a.state] ?? a.state}`;
            });
        // its new cards come out of its light (the run made them); other new cards pop in where they belong
        const origin = lane => { const a = lane.agents.find(x => ran.has(x.key)); return a && lights[a.key].mesh.position; };
        // a real change of column (not the first draw, not a reflow): the arm carries it; until it picks the card up,
        // the card keeps its old place and the others in that cell leave it free (no overlap)
        for (const lane of next.lanes)
            for (const c of lane.cards) {
                const e = cards.get(cardId(lane, c));
                if (prev && e?.data && e.data.column !== c.column && !e.waiting && !e.held && jobs.length < QUEUE) {
                    e.waiting = true;
                    jobs.push(e);
                }
            }
        const taken = new Set([...cards.values()].filter(e => e.waiting && !e.held).map(e => e.at));
        const seen = new Set();
        for (const lane of next.lanes)
            for (const col of next.columns) {
                let i = 0;
                lane.cards.filter(c => c.column === col.key).forEach(c => {
                    while (taken.has(`${lane.key} ${col.key} ${i}`)) i++;
                    const id = cardId(lane, c), place = `${lane.key} ${col.key} ${i}`, at = slot(lane.key, col.key, i++);
                    const e = cards.get(id) ?? cards.set(id, makeCard(lane.key, id, origin(lane) ?? at)).get(id);
                    e.data = c;
                    e.target.copy(at);
                    e.to = place;
                    if (!e.waiting && !e.held) e.at = place;   // where it is (or slides to)
                    e.leaving = false;
                    e.label.e.textContent = c.label;
                    seen.add(id);
                });
                const n = lane.more[col.key] ?? 0, key = `${lane.key} ${col.key}`;
                if (n && !more[key]) more[key] = label('lbl-more', new THREE.Vector3(colX(col.key) + CW - 0.12, 0.02, rowZ(lane.key) + RH - 0.12));
                if (more[key]) more[key].e.textContent = n ? `${n} more` : '';
            }
        for (const e of cards.values()) if (!seen.has(e.id)) e.leaving = true;   // shrinks, then goes
    }

    // ---- the arm: base (turns) → shoulder → elbow → wrist → gripper, nested groups; no scaling anywhere (attach) ----
    const BASE = new THREE.Vector3(-X0 + 1.4, 0, Z0 + rows.length * RH / 2), SHOULDER = 0.8;
    // #134: parked beside the board's back right corner, leaning away from the camera (in perspective, forward = bigger)
    const REST = new THREE.Vector3(BASE.x - 0.9, 3.2, Z0 + 1.2);   // just right of the board's edge: over no card
    const DARK = '#3a4350', JOINT = '#9aa59a', solid = m => { m.castShadow = true; return m; };
    const wing = box(2.4, 0.3, 2.8, '#d4d9d2', BASE.x, -0.15, BASE.z);
    wing.receiveShadow = true;
    scene.add(wing, solid(box(1.3, 0.35, 1.3, DARK, BASE.x, 0.175, BASE.z)));
    const group = (parent, x, y, z, ...meshes) => {
        const g = new THREE.Group();
        g.position.set(x, y, z);
        if (meshes.length) g.add(...meshes.map(solid));   // add() with nothing logs an error
        parent.add(g);
        return g;
    };
    const turn = group(scene, BASE.x, 0.35, BASE.z, box(0.9, 0.5, 0.9, JOINT, 0, 0.25, 0));
    const shoulder = group(turn, 0, SHOULDER - 0.35, 0, box(0.62, 0.62, 0.62, DARK, 0, 0, 0), box(0.42, 0.42, L1, DARK, 0, 0, L1 / 2));
    const elbow = group(shoulder, 0, 0, L1, box(0.56, 0.56, 0.56, JOINT, 0, 0, 0), box(0.36, 0.36, L2, DARK, 0, 0, L2 / 2));
    const wrist = group(elbow, 0, 0, L2);
    const hand = group(wrist, 0, 0, 0, box(0.5, 0.3, 0.5, JOINT, 0, 0, 0), box(0.16, 0.4, 0.16, DARK, 0, -0.35, 0),
        box(0.7, 0.1, 0.62, DARK, 0, -0.58, 0));   // kept level and square to the board: cards stay straight
    const fingers = [-1, 1].map(side => group(hand, 0, -0.75, 0.27 * side, box(0.6, 0.3, 0.06, '#17202a', 0, 0, 0)));
    const led = box(0.12, 0.12, 0.12, JOINT, 0, 0.2, 0.2);
    hand.add(led);
    const tip = group(hand, 0, -GRIP, 0);   // a gripped card hangs here
    const clamp = (x, a, b) => Math.min(b, Math.max(a, x));

    // 2-bone IK (law of cosines) for the wrist at p: turn towards p, then the triangle shoulder-elbow-wrist, elbow up
    const solve = p => {
        const dx = p.x - BASE.x, dz = p.z - BASE.z, r = Math.hypot(dx, dz), h = p.y - SHOULDER;
        turn.rotation.y = Math.atan2(dx, dz);   // every card is left of the base: no jump from +180° to -180°
        const d = clamp(Math.hypot(r, h), Math.abs(L1 - L2) + 0.01, L1 + L2 - 0.001);
        const atElbow = Math.acos(clamp((L1 * L1 + L2 * L2 - d * d) / (2 * L1 * L2), -1, 1));
        const lift = Math.atan2(h, r) + Math.acos(clamp((L1 * L1 + d * d - L2 * L2) / (2 * L1 * d), -1, 1));
        shoulder.rotation.x = -lift;                  // rotation.x < 0 raises the upper arm (it points along +z)
        elbow.rotation.x = Math.PI - atElbow;          // bends the forearm down
        wrist.rotation.x = lift - (Math.PI - atElbow); // level again: the gripper hangs straight down
        hand.rotation.y = -turn.rotation.y;            // and faces the board, whatever the turn
    };

    // moves of the wrist, one after another: straight lines, eased; `to` may be a function (read when the move starts)
    const at = REST.clone(), moves = [], jobs = [];
    let grip = 0, gripTo = 0, idle = 0, nextLook = REVIEW_FIRST, mode = 'idle';
    const go = (to, then, hold = 0) => moves.push({ to, then, hold });
    const over = p => p.clone().setY(p.y + GRIP + LIFT), on = p => p.clone().setY(p.y + GRIP);
    const check = p => {   // a green check above the card where it landed
        const l = label('lbl-check', p.clone().setY(p.y + 0.3));
        l.e.textContent = '✓';
        setTimeout(() => drop(l), 1300);
    };
    function carry(e) {   // reach, grab, lift, move, drop, check: the card's real change of column
        mode = 'job';
        const from = e.group.position.clone();
        go(over(from));
        go(on(from), () => { gripTo = 1; }, 0.2);
        go(on(from), () => { tip.attach(e.group); e.held = true; });          // attach keeps where it is in the world
        go(over(from));
        go(() => over(e.target));                                               // the target as it is now (reflows)
        go(() => on(e.target), () => {
            scene.attach(e.group);
            e.group.position.copy(e.target);
            Object.assign(e, { held: false, waiting: false, at: e.to });
            gripTo = 0;
            check(e.target);
        }, 0.15);
        go(() => over(e.target), () => { if (!jobs.length) go(REST, () => { mode = 'idle'; }); });
    }
    // #134: the arm as a reviewer: it points at what waits longest for a person and says for how long and for whom.
    // It never grabs: a person decides (ADR 0006).
    function review(e) {
        mode = 'look';
        const lane = state.lanes.find(l => l.key === e.id.split('/')[0]), note = label('lbl-wait', null, e.group);
        const above = () => e.group.position.clone().setY(e.group.position.y + GRIP + 0.6);
        go(above, () => {
            note.e.textContent = `${e.data.late ? 'Late: ' : ''}waits ${ago(e.data.since)}${forWhom(lane?.people.map(firstName) ?? [])}`;
        });
        go(above, () => drop(note), REVIEW_HOLD);
        go(REST, () => { mode = 'idle'; });
    }
    const oldest = () => [...cards.values()].filter(e => e.data.column === 'waiting' && e.data.since && !e.leaving && !e.waiting && !e.held)
        .sort((a, b) => Date.parse(a.data.since) - Date.parse(b.data.since))[0];
    function animateArm(dt) {
        const m = moves[0];
        if (m) {
            m.from ??= at.clone();
            m.end ??= typeof m.to === 'function' ? m.to() : m.to;
            m.dur ??= clamp(m.from.distanceTo(m.end) / 7, 0.3, 1.8);
            m.t = (m.t ?? 0) + dt;
            const k = clamp(m.t / m.dur, 0, 1);
            at.lerpVectors(m.from, m.end, k * k * (3 - 2 * k));   // smoothstep: starts and stops softly
            if (m.t >= m.dur + m.hold) { moves.shift(); m.then?.(); }
        } else if (jobs.length) {
            const e = jobs.shift();
            const back = e.at.split(' ')[1] === e.data.column;   // went A→B→A while it waited: nothing to carry
            if (e.leaving || !cards.has(e.id) || back) e.waiting = false; else carry(e);
        } else if ((idle += dt) > nextLook) {   // about once a minute: what waits longest (nothing waits: it rests)
            const e = oldest();
            if (e) review(e);
            idle = 0;
            nextLook = REVIEW_EVERY;
        }
        if (moves.length || jobs.length) idle = 0;
        grip += (gripTo - grip) * Math.min(1, dt * 12);
        fingers.forEach((f, i) => { f.position.z = (i ? 1 : -1) * (0.27 - 0.07 * grip); });
        led.material = mat({ job: '#2f8a5b', look: '#1f5f8b', idle: JOINT }[mode]);
        solve(at);
    }
    solve(at);

    // click: a card opens its panel, a light its agent, anywhere else in a row that row
    const ray = new THREE.Raycaster(), pointer = new THREE.Vector2();
    renderer.domElement.addEventListener('click', e => {
        const r = renderer.domElement.getBoundingClientRect();
        pointer.set((e.clientX - r.left) / r.width * 2 - 1, -((e.clientY - r.top) / r.height) * 2 + 1);
        ray.setFromCamera(pointer, camera);
        let o = ray.intersectObjects(pickable, true)[0]?.object;
        while (o && !o.userData.kind) o = o.parent;
        if (!o) return;
        select(o.userData.kind, o.userData.key);
        panel.scrollIntoView({ block: 'nearest', behavior: 'smooth' });   // the panel sits under the board
    });

    // size: the whole board (and what stands on it) fits, whatever the stage's width
    const edges = [X0 - 0.2, BASE.x + 1.2].flatMap(x => [Z0 - TITLE - 0.2, -Z0 + 0.2].map(z => new THREE.Vector3(x, -0.3, z)))
        .concat([new THREE.Vector3(BASE.x, SHOULDER + L1 + 0.3, BASE.z - 1.2)]);   // the elbow at its highest (a card near the base)
    const v = new THREE.Vector3(), centre = new THREE.Vector3(), side = new THREE.Vector3(), up = new THREE.Vector3();
    const aim = dist => {
        camera.position.copy(centre).addScaledVector(view, dist);
        camera.lookAt(centre);
        camera.updateMatrixWorld();
    };
    const px = z => {   // screen pixels per board unit, across, at depth z (the back row is the smallest)
        const a = v.set(0, 0, z).project(camera).x, b = v.set(1, 0, z).project(camera).x;
        return (b - a) / 2 * stage.clientWidth;
    };
    const resize = () => {
        const w = stage.clientWidth, h = stage.clientHeight;
        if (!w || !h) return;
        renderer.setSize(w, h, false);
        camera.aspect = w / h;
        camera.updateProjectionMatrix();
        // aim, see where the edges land on screen, move the centre and come closer or step back; a few rounds converge
        centre.set(0, 0, 0);
        edges.forEach(p => centre.add(p));
        centre.divideScalar(edges.length);
        let dist = 40;
        for (let i = 0; i < 8; i++) {
            aim(dist);
            let [x0, x1, y0, y1] = [Infinity, -Infinity, Infinity, -Infinity];
            for (const p of edges) {
                v.copy(p).project(camera);
                [x0, x1, y0, y1] = [Math.min(x0, v.x), Math.max(x1, v.x), Math.min(y0, v.y), Math.max(y1, v.y)];
            }
            const halfH = Math.tan(camera.fov * Math.PI / 360) * dist, halfW = halfH * camera.aspect;
            side.setFromMatrixColumn(camera.matrixWorld, 0);
            up.setFromMatrixColumn(camera.matrixWorld, 1);
            centre.addScaledVector(side, (x0 + x1) / 2 * halfW).addScaledVector(up, (y0 + y1) / 2 * halfH);
            dist *= Math.max(x1 - x0, y1 - y0) / 2 / 0.94;   // 0.94: a small margin around the board
        }
        aim(dist);
        labelsBox.style.setProperty('--card-w', `${Math.floor((CARD[0] - 0.2) * px(Z0))}px`);   // the back row's: never too wide
        labelsBox.style.setProperty('--head-w', `${Math.floor((HW - 0.9) * px(Z0))}px`);
        labelsBox.style.setProperty('--col-w', `${Math.floor((CW - 0.2) * px(Z0))}px`);
    };
    new ResizeObserver(resize).observe(stage);
    resize();

    let last = performance.now();
    renderer.setAnimationLoop(now => {
        const dt = Math.min((now - last) / 1000, 0.1), t = now / 1000, ease = 1 - Math.exp(-dt * 8);
        last = now;
        if (!stage.clientWidth) return;   // stage hidden (window made narrow): nothing to draw
        for (const e of cards.values()) {
            if (e.leaving) {
                if (e.held) continue;   // dropped first, then it goes
                e.group.scale.multiplyScalar(1 - ease);
                if (e.group.scale.x < 0.05) { e.group.removeFromParent(); drop(e.label); cards.delete(e.id); pickable.splice(pickable.indexOf(e.group), 1); }
                continue;
            }
            e.group.scale.lerp(v.set(1, 1, 1), ease);
            const chosen = selected?.kind === 'card' && selected.key === e.id;
            if (!e.waiting && !e.held) e.group.position.lerp(v.copy(e.target).setY(e.target.y + (chosen ? 0.08 : 0)), ease);
            const look = e.data.failed ? 'failed' : chosen ? 'chosen' : 'plain';
            if (look !== e.look) {   // only when it changes: no new materials per frame
                e.look = look;
                e.body.material = mat({ failed: '#c0392b', chosen: '#f2c230', plain: '#ffffff' }[look]);
                e.label.e.classList.toggle('lbl-failed', look === 'failed');
            }
        }
        animateArm(dt);
        for (const l of Object.values(lights)) {   // a working agent's light breathes; one that just ran pulses, then rests
            l.flash = Math.max(0, (l.flash ?? 0) - dt);
            l.mesh.scale.y = l.state === 'running' ? 1 + 0.4 * (0.5 + 0.5 * Math.sin(t * 5))
                : l.flash > 0 ? 1 + 0.9 * Math.sin(Math.PI * (1 - l.flash / FLASH)) : 1;
        }
        const w = stage.clientWidth, h = stage.clientHeight;
        for (const l of labels) {
            if (l.follow) l.follow.getWorldPosition(v).setY(v.y + CARD[1]); else v.copy(l.pos);
            v.project(camera);
            l.e.style.left = `${(v.x + 1) / 2 * w}px`;
            l.e.style.top = `${(1 - v.y) / 2 * h}px`;
            if (l.follow) l.e.style.opacity = l.follow.scale.x > 0.6 ? '' : '0';
        }
        renderer.render(scene, camera);
    });
    return { update };
}

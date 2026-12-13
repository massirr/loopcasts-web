// #105/#129/#162: Admin › Office, Marieke's home. Polls the page's State JSON every few seconds while the tab is visible
// and draws three things from it: "Waiting for you" (the gate, ADR 0008), the latest steps of every case, and the board:
// a card per case, a row per agent, a column per stage. The board is 3D (three.js, vendored in wwwroot/lib/three) or an
// HTML card grid, the accessible version: phones and reduced motion only get the grid (CSS hides the stage, so three.js
// isn't even downloaded), no WebGL falls back to it, and anyone can switch. Data goes in as text (textContent), never HTML.
const root = document.getElementById('office');
const stage = document.getElementById('office-stage');
const labelsBox = document.getElementById('office-labels');
const grid = document.getElementById('office-grid');
const waitingBox = document.getElementById('office-waiting');
const feedBox = document.getElementById('office-feed');
const updated = document.getElementById('office-updated');
const toggle = document.getElementById('office-view');
const POLL_MS = 4000;
const IDLE_MS = 15 * 60 * 1000;   // a forgotten tab stops asking (Azure F1 CPU minutes, and the login doesn't stay alive)

// loopcasts-ui colours, one per row (never the course-level colours); a neutral tone for the orchestrator's triage
const COLOR = { triage: '#5a6573', support: '#1f5f8b', finance: '#2f8a5b', content: '#f2c230', marketing: '#b7791f', it: '#17202a' };
const WORDS = { working: 'working', idle: 'checking in', paused: 'paused', away: 'not checking in' };
const MARIEKE = 'WaitingForMarieke', DONE = 'Done';

let state = null, gridSig = '', waitingSig = '', feedSig = '', timer = null, scene3d = null, starting3d = null;
let ended = false, lastActive = Date.now();

// #145: approving happens on Admin › Approvals, often in this same tab. Coming back loads the page fresh, so this tab
// keeps the board it last drew (sessionStorage: this tab only) and draws that first: the arm then carries what changed
// meanwhile. Older than the idle pause: start from today's board as it is. Only the board is kept (no steps), only
// while the 3D board shows, and another login's board in this tab is removed.
const SAVED = `loopcasts-office-board:${root.dataset.viewer}`;   // per login (a shared computer)
const saved = (() => {
    try {
        for (const k of Object.keys(sessionStorage)) if (k.startsWith('loopcasts-office-board:') && k !== SAVED) sessionStorage.removeItem(k);
        const s = JSON.parse(sessionStorage.getItem(SAVED));
        return s && Date.now() - s.at < IDLE_MS ? { ...s.state, at: s.at } : null;
    } catch { return null; }
})();
const save = s => {
    try { sessionStorage.setItem(SAVED, JSON.stringify({ at: Date.now(), state: { columns: s.columns, lanes: s.lanes } })); }
    catch { /* full or blocked: no carry after a reload */ }
};
const sameKeys = (a, b) => a.map(x => x.key).join() === b.map(x => x.key).join();

const el = (tag, props = {}, ...kids) => {
    const e = Object.assign(document.createElement(tag), props);
    e.append(...kids.filter(k => k !== null && k !== undefined && k !== false));
    return e;
};
const link = (href, key, ...kids) => {   // a link the redraw can give the focus back to (keepFocus)
    const a = el('a', { href }, ...kids);
    a.dataset.key = key;
    return a;
};
// how long a card is in its stage: minutes, hours, days (the grid redraws when this text changes, about once a minute)
const ago = iso => {
    const m = Math.floor((Date.now() - Date.parse(iso)) / 60000);
    return m < 1 ? 'just now' : m < 60 ? `${m} min` : m < 48 * 60 ? `${Math.floor(m / 60)} h` : `${Math.floor(m / 1440)} days`;
};
// a moment as a time today, else day and time: the words never change, so a live region never repeats itself
const time = iso => {
    const at = new Date(iso), hm = at.toLocaleTimeString('en-GB', { hour: '2-digit', minute: '2-digit' });
    return at.toDateString() === new Date().toDateString() ? hm : `${at.toLocaleDateString('en-GB', { day: '2-digit', month: '2-digit' })} ${hm}`;
};
const columnName = key => state.columns.find(c => c.key === key)?.name ?? key;
const how = c => c.column === DONE ? `done at ${time(c.doneAt)}` : ago(c.since);
// everything a card says, for its tooltip and its accessible name (the 3D label shows the reference and the title)
const describe = (c, lane) => `${c.ref} ${c.title}. ${columnName(c.column)} in ${lane.name}, with ${c.who}, ${how(c)}${c.late ? ', late' : ''}.`;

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
        renderWaiting();
        renderFeed();
        renderGrid();
        start3dOnce();
        if (starting3d && !stage.hidden) save(state);   // only the 3D board carries cards; the grid needs no "before"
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

// ---------- 3D or the grid ----------
// The stage shows on a wide screen with motion allowed (CSS) and when 3D is chosen (data-view, kept per browser).
const VIEW = 'loopcasts-office-view';
const can3d = () => getComputedStyle(stage).display !== 'none';
const setView = v => {
    root.dataset.view = v;
    toggle.setAttribute('aria-pressed', String(v === '3d'));
};
function start3dOnce() {
    if (starting3d || !state || !can3d()) return;   // loads three.js now, not before, so the grid never waits for it
    starting3d = start3d(state).then(s => {
        scene3d = s;
        // #145: a board saved before a deploy (other rows or columns) or one that fails to draw: today's as it is
        // (3D may start long after the page loaded: a window made wider an hour later starts fresh too)
        const from = saved && Date.now() - saved.at < IDLE_MS && sameKeys(saved.lanes, state.lanes) && sameKeys(saved.columns, state.columns) ? saved : null;
        try { s?.update(null, from ?? state); if (from) s?.update(from, state); } catch { s?.update(null, state); }
    })
        .catch(() => { stage.hidden = true; toggle.hidden = true; setView('grid'); })   // no three.js or WebGL: the grid
        .finally(() => document.getElementById('office-loading')?.remove());
}
setView((() => { try { return localStorage.getItem(VIEW); } catch { return null; } })() === 'grid' ? 'grid' : '3d');   // blocked: 3D
toggle.hidden = false;
toggle.addEventListener('click', () => {
    setView(root.dataset.view === '3d' ? 'grid' : '3d');
    try { localStorage.setItem(VIEW, root.dataset.view); } catch { /* blocked: this visit only */ }
    start3dOnce();
});
start();

// ---------- "Waiting for you", the feed and the grid ----------
// rebuild a box; a link focused inside it gets the focus back (keyboard users don't lose their place)
function keepFocus(box, kids) {
    const a = document.activeElement, key = box.contains(a) ? a.dataset.key : null;
    box.replaceChildren(...kids);
    if (key) box.querySelector(`[data-key="${CSS.escape(key)}"]`)?.focus();
}

function renderWaiting() {
    const sig = JSON.stringify(state.waiting);
    if (sig === waitingSig) return;   // aria-live: only announce real changes
    waitingSig = sig;
    keepFocus(waitingBox, !state.waiting.length
        ? [el('p', { className: 'muted', textContent: 'Nothing waits for you. An agent asks here when a refund, a discount or a promise to a customer needs your yes, or when it has a question.' })]
        : [el('ul', { className: 'requests' }, ...state.waiting.map(r => el('li', {},
            link(r.link, r.key, r.what),   // #197: a request or a question
            r.case && el('span', { className: 'wrap-any', textContent: r.case }),
            el('span', { className: 'small muted' }, r.late && el('strong', { className: 'state-late', textContent: 'Late. ' }),
                `Asked at ${time(r.since)}.`))))]);
}

function renderFeed() {
    const sig = JSON.stringify(state.feed.map(s => s.id));
    if (sig === feedSig) return;
    feedSig = sig;
    const top = feedBox.scrollTop;   // a new step doesn't send Marieke back to the top while she reads
    keepFocus(feedBox, !state.feed.length ? [el('li', { className: 'muted', textContent: 'No steps yet.' })]
        : state.feed.map(s => el('li', {},
            el('p', { className: 'feed-head' }, el('span', { className: 'num', textContent: time(s.at) }),
                s.whoLink ? link(s.whoLink, `step:${s.id}:who`, s.who) : el('span', { textContent: s.who }),
                el('strong', { textContent: s.kind }), link(s.link, `step:${s.id}:case`, `${s.case} ${s.title}`)),
            el('p', { className: 'small wrap-any', textContent: s.text }))));
    feedBox.scrollTop = top;
}

// #162: the board as HTML, the same rows, columns and cards as the 3D board; a card is the link to its case
function renderGrid() {
    const sig = JSON.stringify([state.columns, state.lanes, state.lanes.flatMap(l => l.cards.map(how))]);
    if (sig === gridSig) return;   // unchanged: keep the DOM (and the keyboard focus) as it is
    gridSig = sig;
    const head = el('div', { className: 'og-head' }, el('span'),
        ...state.columns.map(c => el('span', { className: c.key === MARIEKE ? 'og-marieke' : '', textContent: c.name })));
    head.setAttribute('aria-hidden', 'true');   // each cell names its column itself
    const lanes = state.lanes.map(lane => {
        const key = el('span', { className: 'swatch' });
        key.style.background = COLOR[lane.key];
        return el('section', { className: 'og-lane' },
            el('div', { className: 'og-who' }, el('h3', {}, key, lane.name),
                link(lane.agent.link, `agent:${lane.agent.key}`, lane.agent.name),
                el('span', { className: `small state-${lane.agent.state}`, textContent: WORDS[lane.agent.state] ?? lane.agent.state })),
            ...state.columns.map(col => {
                const cards = lane.cards.filter(c => c.column === col.key), more = lane.more[col.key] ?? 0;
                const cell = el('div', { className: `og-cell${col.key === MARIEKE ? ' og-marieke' : ''}${cards.length ? '' : ' og-empty'}` },
                    el('p', { className: 'og-col', textContent: col.name }));
                if (cards.length) cell.append(el('ul', {}, ...cards.map(c => el('li', {}, Object.assign(
                    link(c.link, c.key, el('span', { className: 'wrap-any' }, el('strong', { textContent: c.ref }), ` ${c.title}`),
                        el('span', { className: 'og-meta' }, c.late && el('strong', { className: 'state-late', textContent: 'Late ' }), `${c.who}, ${how(c)}`)),
                    { className: 'og-card' })))));
                if (more) cell.append(el('p', { className: 'small' }, link(lane.agent.link, `more:${lane.key}:${col.key}`, `${more} more`)));
                return cell;
            }));
    });
    keepFocus(grid, [head, ...lanes]);
}

// ---------- the 3D board (#129) ----------
// A board on a table, seen from the front and above: a row per agent (its name and its light on the left), a column per
// stage, each case a card with its reference and title as an HTML link on it. Board units; y is up, the board's top is 0.
const HW = 3.4, CW = 2.9, RH = 2.45, TITLE = 0.9;     // header width, column width, row depth, the column titles' strip
const CARD = [2.6, 0.18, 0.42];                        // a card: width, thickness, depth; one per line
const LINES = 4;                                       // cards a cell shows (= Office.Cap; the rest is "N more")
const LIGHT = { working: '#2f8a5b', idle: '#9aa59a', paused: '#d4d9d2', away: '#b7791f' };
// #129 step 4: the robot arm stands on a wing at the board's right edge. Behind the board its elbow (up to 9 high to reach
// the far corner) would double the stage's height; beside it, the elbow stays within the board's height on screen.
const L1 = 8.6, L2 = 8.2, GRIP = 0.86, LIFT = 1.2;    // upper arm, forearm (#162: reach the New column), grip, carry height
const QUEUE = 4;                                       // more moves at once (a long pause): the rest just slide
const REVIEW_FIRST = 6, REVIEW_EVERY = 60, REVIEW_HOLD = 3.5;   // #134: seconds; the first look soon after the page opens
const FLASH = 1.2;                                      // #136: seconds an agent's light pulses after it did a step

async function start3d(first) {
    // fails (offline, blocked, no WebGL): the caller hides the stage and shows the grid
    const THREE = await import('/lib/three/three.module.js');
    const renderer = new THREE.WebGLRenderer({ antialias: true, alpha: true });
    renderer.setPixelRatio(Math.min(devicePixelRatio, 2));
    renderer.shadowMap.enabled = true;   // soft shadows (PCF + radius, r187): what shows that cards and the arm stand on the board
    renderer.domElement.setAttribute('aria-hidden', 'true');   // the card labels are the links; the picture adds nothing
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
    Object.assign(sun.shadow.camera, { left: -14, right: 14, top: 14, bottom: -14, near: 1, far: 44 });
    sun.shadow.radius = 3;
    scene.add(sun, sun.target);
    // #134: perspective (the back row smaller than the front: the board reads as 3D), from the front, UP degrees above
    // (turned, the rows slope and read worse); resize() finds where to stand so everything fits
    const camera = new THREE.PerspectiveCamera(22, 1, 0.5, 400);   // a long lens: depth shows, the back rows stay readable
    const UP = 62 * Math.PI / 180, view = new THREE.Vector3(0, Math.sin(UP), Math.cos(UP));

    // one material per colour and one geometry per size, shared: redrawing never makes new GPU buffers
    const materials = {}, boxes = {};
    const mat = color => (materials[color] ??= new THREE.MeshLambertMaterial({ color }));
    const box = (w, h, d, color, x, y, z) => {
        const m = new THREE.Mesh(boxes[`${w} ${h} ${d}`] ??= new THREE.BoxGeometry(w, h, d), mat(color));
        m.position.set(x, y, z);
        return m;
    };
    const labels = new Set();
    const label = (className, pos, follow, tag = 'div') => {
        const l = { e: el(tag, { className: `lbl ${className}` }), pos, follow };
        if (tag === 'div') l.e.setAttribute('aria-hidden', 'true');   // names on the board: every card link says them itself
        labelsBox.append(l.e);
        labels.add(l);
        return l;
    };
    const drop = l => { l.e.remove(); labels.delete(l); };
    const pickable = [];   // what a click can hit: cards (their case) and a row's header or light (its agent)
    const tag = (o, link) => { o.userData = { link }; pickable.push(o); return o; };

    // the table top, a white cell per row and stage (Waiting for Marieke in the sign colour), the titles; per row its
    // agent's light, its name and state beside it (a link to the agent's page)
    const D = rows.length * RH + TITLE;
    const floor = box(W + 0.4, 0.3, D + 0.4, '#d4d9d2', 0, -0.15, Z0 - TITLE + D / 2);
    floor.receiveShadow = true;
    scene.add(floor);
    const lights = {};
    for (const lane of first.lanes) {
        const z = rowZ(lane.key) + RH / 2;
        const cells = [tag(box(HW - 0.08, 0.02, RH - 0.08, '#f6f7f4', X0 + HW / 2, 0.01, z), lane.agent.link),
            box(0.14, 0.03, RH - 0.08, COLOR[lane.key], X0 + 0.11, 0.015, z),
            ...cols.map(col => box(CW - 0.08, 0.02, RH - 0.08, col === MARIEKE ? '#f7ecc4' : '#eef1ec', colX(col) + CW / 2, 0.01, z))];
        cells.forEach(c => { c.receiveShadow = true; });
        scene.add(...cells);
        label('lbl-lane', new THREE.Vector3(X0 + 0.35, 0.02, rowZ(lane.key) + 0.45)).e.textContent = lane.name;
        const mesh = tag(box(0.3, 0.3, 0.3, LIGHT.idle, X0 + 0.55, 0.15, rowZ(lane.key) + 1.25), lane.agent.link);
        mesh.castShadow = true;
        scene.add(mesh);
        const l = label('lbl-agent', new THREE.Vector3(X0 + 0.85, 0.02, rowZ(lane.key) + 1.3), null, 'a');
        l.e.href = lane.agent.link;
        lights[lane.key] = { mesh, label: l };
    }
    for (const col of first.columns) label('lbl-col', new THREE.Vector3(colX(col.key) + CW / 2, 0.02, Z0 - 0.12)).e.textContent = col.name;

    // cards: one per line, LINES a cell (the server sends at most that many; the rest is "N more")
    const cards = new Map(), more = {};
    const slot = (lane, col, i) => new THREE.Vector3(colX(col) + CW / 2, 0.02, rowZ(lane) + 0.4 + i * 0.55);
    const makeCard = (id, at) => {
        const group = new THREE.Group();
        const body = box(...CARD, '#ffffff', 0, CARD[1] / 2, 0), stripe = box(0.12, CARD[1] + 0.004, CARD[2], '#ffffff', -CARD[0] / 2 + 0.07, CARD[1] / 2, 0);
        body.castShadow = true;
        group.add(body, stripe);
        group.position.copy(at);
        group.scale.setScalar(0.01);   // pops in
        scene.add(group);
        pickable.push(group);
        return { id, group, body, stripe, target: at.clone(), label: label('lbl-card', null, group, 'a'), look: '' };
    };
    // its row's colour: where it lies now (a carried card takes its new row's colour when the arm puts it down)
    const paint = e => { e.stripe.material = mat(COLOR[e.data.lane]); };

    function update(prev, next) {
        // #136/#162: an agent with a new step since the last poll (its case moved, it replied, it asked) pulses its light
        const last = prev?.feed ? Math.max(0, ...prev.feed.map(s => s.id)) : Infinity;
        const acted = new Set((next.feed ?? []).filter(s => s.id > last).map(s => s.whoLink));
        for (const lane of next.lanes) {
            const a = lane.agent, l = lights[lane.key], just = acted.has(a.link);
            if (!l) continue;
            l.state = a.state;
            if (just) l.flash = FLASH;
            l.mesh.material = mat(LIGHT[a.state] ?? LIGHT.idle);
            l.label.e.dataset.state = a.state;
            l.label.e.replaceChildren(el('span', { textContent: a.name }), el('span', { className: 'lbl-state', textContent: just ? 'just did a step' : WORDS[a.state] ?? a.state }));
        }
        // a real change of row or column (not the first draw, not a reflow): the arm carries it; until it picks the card
        // up, the card keeps its old place and the others in that cell leave it free (no overlap)
        for (const lane of next.lanes)
            for (const c of lane.cards) {
                const e = cards.get(c.key);
                if (prev && e?.data && (e.data.column !== c.column || e.data.lane !== lane.key) && !e.waiting && !e.held && jobs.length < QUEUE) {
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
                    while (i < LINES && taken.has(`${lane.key} ${col.key} ${i}`)) i++;
                    const place = `${lane.key} ${col.key} ${i}`, at = slot(lane.key, col.key, Math.min(i++, LINES - 1));
                    const e = cards.get(c.key) ?? cards.set(c.key, makeCard(c.key, at)).get(c.key);
                    e.data = { ...c, lane: lane.key };
                    e.group.userData = { link: c.link };
                    e.target.copy(at);
                    e.to = place;
                    if (!e.waiting && !e.held) { e.at = place; paint(e); }   // where it is (or slides to)
                    e.leaving = false;
                    const l = e.label.e, words = describe(c, lane);
                    if (l.title !== words) {   // only when it changes: no DOM work every poll
                        l.href = c.link;
                        l.title = words;
                        l.setAttribute('aria-label', words);
                        l.replaceChildren(el('strong', { textContent: c.ref }), ` ${c.title}`);
                    }
                    seen.add(c.key);
                });
                const n = lane.more[col.key] ?? 0, key = `${lane.key} ${col.key}`;
                if (n && !more[key]) more[key] = label('lbl-more', new THREE.Vector3(colX(col.key) + CW - 0.12, 0.02, rowZ(lane.key) + RH - 0.14));
                if (more[key]) more[key].e.textContent = n ? `${n} more` : '';
            }
        for (const e of cards.values()) if (!seen.has(e.id)) e.leaving = true;   // shrinks, then goes
    }

    // ---- the arm: base (turns) → shoulder → elbow → wrist → gripper, nested groups; no scaling anywhere (attach) ----
    const BASE = new THREE.Vector3(-X0 + 1.4, 0, Z0 + rows.length * RH / 2), SHOULDER = 0.8;
    // #134/#162: parked folded up behind its base, on the wing: over no card or label
    const REST = new THREE.Vector3(BASE.x, 2.6, BASE.z - 4.5);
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
    function carry(e) {   // reach, grab, lift, move, drop, check: the case's real hand-off or change of stage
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
            paint(e);
            gripTo = 0;
            check(e.target);
        }, 0.15);
        go(() => over(e.target), () => { if (!jobs.length) go(REST, () => { mode = 'idle'; }); });
    }
    // #134: the arm as a reviewer: it points at the case that waits longest for Marieke and says for how long.
    // It never grabs: she decides (ADR 0008).
    function review(e) {
        mode = 'look';
        const note = label('lbl-wait', null, e.group);
        const above = () => e.group.position.clone().setY(e.group.position.y + GRIP + 0.6);
        go(above, () => { note.e.textContent = `${e.data.late ? 'Late: ' : ''}waits ${ago(e.data.since)} for you`; });
        go(above, () => drop(note), REVIEW_HOLD);
        go(REST, () => { mode = 'idle'; });
    }
    const oldest = () => [...cards.values()].filter(e => e.data.column === MARIEKE && !e.leaving && !e.waiting && !e.held)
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
            const e = jobs.shift(), [lane, col] = e.at.split(' ');
            const back = lane === e.data.lane && col === e.data.column;   // went A→B→A while it waited: nothing to carry
            if (e.leaving || !cards.has(e.id) || back) { e.waiting = false; paint(e); } else carry(e);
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

    // click: a card opens its case, a row's header or light its agent's page
    const ray = new THREE.Raycaster(), pointer = new THREE.Vector2();
    renderer.domElement.addEventListener('click', e => {
        const r = renderer.domElement.getBoundingClientRect();
        pointer.set((e.clientX - r.left) / r.width * 2 - 1, -((e.clientY - r.top) / r.height) * 2 + 1);
        ray.setFromCamera(pointer, camera);
        let o = ray.intersectObjects(pickable, true)[0]?.object;
        while (o && !o.userData.link) o = o.parent;
        if (o) location.href = o.userData.link;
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
        // label widths: a card's from the middle row (one card a line: a back-row label may reach a little past its card,
        // never onto another); the header's and a column's from the back row (the smallest), so they never run over
        labelsBox.style.setProperty('--card-w', `${Math.floor((CARD[0] - 0.3) * px(0))}px`);
        labelsBox.style.setProperty('--head-w', `${Math.floor((HW - 1.0) * px(Z0))}px`);
        labelsBox.style.setProperty('--col-w', `${Math.floor((CW - 0.2) * px(Z0))}px`);
    };
    new ResizeObserver(resize).observe(stage);
    resize();

    let last = performance.now();
    renderer.setAnimationLoop(now => {
        const dt = Math.min((now - last) / 1000, 0.1), t = now / 1000, ease = 1 - Math.exp(-dt * 8);
        last = now;
        if (!stage.clientWidth) return;   // stage hidden (the grid chosen, or the window made narrow): nothing to draw
        for (const e of cards.values()) {
            if (e.leaving) {
                if (e.held) continue;   // dropped first, then it goes
                e.group.scale.multiplyScalar(1 - ease);
                if (e.group.scale.x < 0.05) { e.group.removeFromParent(); drop(e.label); cards.delete(e.id); pickable.splice(pickable.indexOf(e.group), 1); }
                continue;
            }
            e.group.scale.lerp(v.set(1, 1, 1), ease);
            if (!e.waiting && !e.held) e.group.position.lerp(e.target, ease);
            const look = e.data.late ? 'late' : 'plain';
            if (look !== e.look) {   // only when it changes: no new materials per frame
                e.look = look;
                e.body.material = mat(look === 'late' ? '#f3d9d4' : '#ffffff');   // more than a day in this stage
            }
        }
        animateArm(dt);
        for (const l of Object.values(lights)) {   // a working agent's light breathes; one that just did a step pulses
            l.flash = Math.max(0, (l.flash ?? 0) - dt);
            l.mesh.scale.y = l.state === 'working' ? 1 + 0.4 * (0.5 + 0.5 * Math.sin(t * 5))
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

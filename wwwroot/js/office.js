// #105: the live 3D office (Admin › Office). Polls the page's State JSON every few seconds while the tab is visible,
// draws rooms, people and agents with three.js (vendored in wwwroot/lib/three) and keeps the list beside it in sync.
// The list is the accessible version (keyboard, screen readers); phones and reduced motion only get the list (CSS
// hides the stage, so three.js isn't even downloaded). All data goes into the page as text (textContent), never as HTML.
const root = document.getElementById('office');
const stage = document.getElementById('office-stage');
const labelsBox = document.getElementById('office-labels');
const list = document.getElementById('office-list');
const panel = document.getElementById('office-panel');
const updated = document.getElementById('office-updated');
const POLL_MS = 4000;
const IDLE_MS = 15 * 60 * 1000;   // a forgotten tab stops asking (Azure F1 CPU minutes, and the login doesn't stay alive)

// loopcasts-ui colours, one per department (never the course-level colours); neutral tones for shared rooms
const COLOR = {
    reception: '#d4d9d2', support: '#1f5f8b', content: '#f2c230', marketing: '#b7791f',
    finance: '#2f8a5b', approvals: '#5a6573', it: '#17202a', coder: '#9aa59a',
};
const WORDS = { running: 'working', failing: 'failed on its last run', paused: 'paused', idle: 'idle' };

let state = null, listSig = '', panelSig = '', selected = null, timer = null, scene3d = null, starting3d = null;
let ended = false, lastActive = Date.now();

const el = (tag, props = {}, ...kids) => {
    const e = Object.assign(document.createElement(tag), props);
    e.append(...kids.filter(k => k !== null && k !== undefined && k !== false));
    return e;
};
const plural = (n, one, many) => `${n} ${n === 1 ? one : many}`;
const time = iso => new Date(iso).toLocaleString('en-GB', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' });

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
            starting3d = start3d(state).then(s => { scene3d = s; s?.update(null, state); })
                .catch(() => { stage.hidden = true; })   // no model, no three.js or a first draw that fails: the list stays
                .finally(() => document.getElementById('office-loading')?.remove());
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
    const sig = JSON.stringify([state.columns, state.lanes]);
    if (sig === listSig) return;   // unchanged: keep the DOM (and the keyboard focus) as it is
    listSig = sig;
    const head = el('tr', {}, el('th', { scope: 'col', textContent: 'Department' }),
        ...state.columns.map(c => el('th', { scope: 'col', textContent: c.name })));
    const rows = state.lanes.map(lane => {
        const key = el('span', { className: 'key' });
        key.style.background = COLOR[lane.key];
        return el('tr', {},
            el('th', { scope: 'row' }, key, linkButton(lane.name, 'lane', lane.key),
                lane.agents.length > 0 && el('ul', { className: 'board-lights' },
                    ...lane.agents.map(a => el('li', {}, linkButton(a.name, 'agent', a.key), ' ', light(a))))),
            ...state.columns.map(col => {
                const cards = lane.cards.filter(c => c.column === col.key), more = lane.more[col.key] ?? 0;
                const cell = el('td', {});
                cell.dataset.col = col.name;   // the column's name above the cell on phones (CSS)
                if (cards.length) cell.append(el('ul', {}, ...cards.map(c => el('li', { className: 'board-card' },
                    el('span', {}, c.failed && el('strong', { className: 'state-failing', textContent: 'Failed: ' }),
                        linkButton(c.label, 'card', cardId(lane, c))),
                    el('span', { className: 'small', textContent: c.detail })))));
                if (more) cell.append(el('p', { className: 'small muted board-more', textContent: `${more} more` }));
                return cell;
            }));
    });
    keepFocus(list, [el('div', { className: 'table-scroll' },
        el('table', { className: 'table table-dense board' }, el('thead', {}, head), el('tbody', {}, ...rows)))]);
}

function select(kind, key) {
    selected = { kind: kind === 'room' ? 'lane' : kind, key };   // the 3D office still says "room" (#129 step 3 replaces it)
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
    const sig = JSON.stringify([selected, thing]);   // only what this panel shows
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
        el('p', {}, card.link ? el('a', { href: card.link, textContent: `Open ${pageName(card.link)}` }) : linkButton(lane.name, 'lane', lane.key)),
    ];
}

function agentPanel(a) {
    const approvals = state.lanes.find(l => l.key === 'approvals')?.link;
    return [
        el('h3', { textContent: a.name }),
        el('p', {}, stateText(a), `. Works for ${a.owner}.`),
        el('p', { textContent: `${plural(a.pending, 'proposal', 'proposals')} waiting for approval.` }),
        a.instructions && el('p', { className: 'small', textContent: `Instructions: ${a.instructions}` }),
        a.runs.length > 0 && el('ul', { className: 'small' }, ...a.runs.map(r => el('li', { textContent: `${time(r.at)}: ${r.result}` }))),
        el('p', {}, a.link && el('a', { href: a.link, textContent: 'Open Agents' }), a.link && approvals && ' ',
            approvals && el('a', { href: approvals, textContent: 'Open Approvals' })),
    ];
}

// ---------- the 3D office ----------
// #123: the floor is "Isometric office" by Companion_Cube (CC-BY-4.0, credit in wwwroot/models/README.md). Where each
// room is in it, in model units on the floor [x, z], measured once from a top view: `sign` = its label ([x, z, height],
// placed so no label covers a figure or a waiting badge; checked with all six agents at 1150-1700 px), `people` = chairs at its desks,
// `bot` = where its agent stands, `work` = where an agent reads that room's data (default: `bot`), `door` = the way out
// to the front aisle (z 6.3), so walking robots follow the aisles instead of crossing desks and glass.
const MODEL = '/models/isometric-office.glb';
const AREA = {
    reception: { sign: [-1.8, 4.9], people: [[-0.7, 4.9]], bot: [-2.2, 5.6], door: [[-2.2, 6.3]] },
    support: { sign: [-1.0, 1.4], people: [[-2.3, 1.4], [-0.8, 0.8], [-1.1, 2.4]], bot: [-2.9, 1.9], door: [[-2.9, 6.3]] },
    content: { sign: [-8.2, 4.1], people: [[-6.4, 3.9], [-8.2, 3.5], [-7.4, 5.1]], bot: [-8.3, 4.8], door: [[-8.3, 5.9], [-6.6, 6.3]] },
    marketing: { sign: [-4.0, 3.2], people: [[-5.3, 3.4], [-4.1, 5.4]], bot: [-3.6, 4.4], door: [[-3.3, 6.3]] },
    finance: { sign: [-3.3, 7.4, 2.4], people: [[-3.9, 9.3]], bot: [-5.0, 7.8], work: [-5.0, 9.4], door: [[-4.5, 7.4], [-4.3, 6.3]] },
    approvals: { sign: [-7.6, 8.6], people: [[-6.1, 8.3], [-6.4, 9.3]], bot: [-7.75, 7.35], door: [[-7.75, 6.3]] },
    it: { sign: [-8.4, 0.8], people: [[-8.4, 0.4]], bot: [-9.3, 1.2], work: [-7.3, 1.45], door: [[-9.0, 1.45], [-8.0, 2.3], [-9.0, 2.3], [-9.0, 6.3]] },
    coder: { sign: [-4.3, 0.8], people: [[-5.1, 0.5], [-3.6, 0.8]], bot: [-4.6, 1.4], work: [-3.4, 1.9], door: [[-4.3, 2.2], [-2.9, 2.2], [-2.9, 6.3]] },
};
const SKIN = ['#f1c9a5', '#d9a77e', '#a86f4c', '#6e4630'], HAIR = ['#2b2118', '#6b4a2b', '#c89b52', '#17202a', '#8a3324'];
const FACE_CAMERA = Math.PI / 4;   // the camera looks from the open front-right corner

async function start3d(first) {
    // fails (offline, blocked, no model): the caller hides the stage and the list stays
    const [THREE, { GLTFLoader }, { MeshoptDecoder }] = await Promise.all([import('/lib/three/three.module.js'),
        import('/lib/three/addons/loaders/GLTFLoader.js'), import('/lib/three/addons/libs/meshopt_decoder.module.js')]);
    const office = await new GLTFLoader().setMeshoptDecoder(MeshoptDecoder).loadAsync(MODEL);
    let renderer;
    try { renderer = new THREE.WebGLRenderer({ antialias: true, alpha: true }); }
    catch { stage.hidden = true; return null; }                     // no WebGL: the list stays
    renderer.setPixelRatio(Math.min(devicePixelRatio, 2));
    stage.prepend(renderer.domElement);

    const scene = new THREE.Scene();
    scene.add(office.scene);
    const center = new THREE.Box3().setFromObject(office.scene).getCenter(new THREE.Vector3());
    const camera = new THREE.OrthographicCamera(-1, 1, 1, -1, 0.1, 100);
    camera.position.copy(center).add(new THREE.Vector3(20, 20, 20));   // isometric, from the open corner
    camera.lookAt(center);
    scene.add(new THREE.HemisphereLight(0xffffff, 0x999999, 2.5));
    const sun = new THREE.DirectionalLight(0xffffff, 1.5);
    sun.position.set(3, 10, 6);
    scene.add(sun);

    // one material per colour and one geometry per size, shared: redrawing never makes new GPU buffers
    const materials = {}, boxes = {};
    const mat = color => (materials[color] ??= new THREE.MeshLambertMaterial({ color }));
    const box = (w, h, d, color, x, y, z) => {
        const m = new THREE.Mesh(boxes[`${w} ${h} ${d}`] ??= new THREE.BoxGeometry(w, h, d), mat(color));
        m.position.set(x, y, z);
        return m;
    };
    const floor = ([x, z]) => new THREE.Vector3(x, 0, z);
    const labels = [];
    const label = (className, pos, follow) => {
        const e = el('div', { className: `office-label ${className}` });
        labelsBox.append(e);
        const l = { e, pos, follow };
        labels.push(l);
        return l;
    };
    const signs = {};
    for (const room of first.rooms)
        if (AREA[room.key]) {
            const [x, z, y = 2.1] = AREA[room.key].sign;
            signs[room.key] = label('', new THREE.Vector3(x, y, z));
        }

    // the pile of proposals on the meeting table (Approvals)
    const pile = new THREE.Group();
    scene.add(pile);
    let pileSize = -1;
    const showPile = n => {
        if (n === pileSize) return;
        pileSize = n;
        pile.clear();
        for (let i = 0; i < Math.min(n, 12); i++)
            pile.add(box(0.3, 0.025, 0.22, i % 2 ? '#ffffff' : '#f6f7f4', -7.0 + (i % 3) * 0.02, 0.79 + i * 0.03, 8.6));
    };

    // people: a voxel figure at a chair of their room, shirt in the department's colour, looks from their name
    const hash = s => [...s].reduce((h, c) => (h * 31 + c.charCodeAt(0)) >>> 0, 7);
    const makePerson = (name, color) => {
        const h = hash(name), skin = SKIN[h % SKIN.length], hair = HAIR[(h >>> 3) % HAIR.length];
        const fig = new THREE.Group();
        fig.add(box(0.14, 0.5, 0.16, '#3a4350', -0.08, 0.25, 0), box(0.14, 0.5, 0.16, '#3a4350', 0.08, 0.25, 0),   // legs
            box(0.42, 0.5, 0.24, color, 0, 0.75, 0),                                                             // shirt
            box(0.1, 0.46, 0.14, color, -0.26, 0.74, 0), box(0.1, 0.46, 0.14, color, 0.26, 0.74, 0),             // arms
            box(0.3, 0.3, 0.28, skin, 0, 1.16, 0),                                                               // head
            box(0.32, 0.1, 0.3, hair, 0, 1.33, 0), box(0.32, 0.22, 0.06, hair, 0, 1.22, -0.14),                   // hair
            box(0.05, 0.05, 0.02, '#17202a', -0.07, 1.18, 0.145), box(0.05, 0.05, 0.02, '#17202a', 0.07, 1.18, 0.145));  // eyes
        return fig;
    };
    const people = new THREE.Group();
    scene.add(people);
    let peopleLabels = [], peopleSig = '';
    const showPeople = list => {
        people.clear();
        peopleLabels.forEach(l => { l.e.remove(); labels.splice(labels.indexOf(l), 1); });
        peopleLabels = [];
        const perRoom = {};
        for (const p of list) {
            const area = AREA[p.room];
            if (!area) continue;
            const n = perRoom[p.room] = (perRoom[p.room] ?? 0) + 1;
            const pos = floor(area.people[(n - 1) % area.people.length]);
            pos.x += Math.floor((n - 1) / area.people.length) * 0.45;   // more people than chairs: stand beside
            const fig = makePerson(p.name, COLOR[p.room]);
            fig.position.copy(pos);
            fig.rotation.y = FACE_CAMERA;
            fig.userData = { kind: 'room', key: p.room };
            people.add(fig);
            if (p.waiting > 0) {   // names are in the list and the panel; here only the number waiting for them
                const badge = label('office-badge', pos.clone().setY(1.75));
                badge.e.textContent = String(p.waiting);
                peopleLabels.push(badge);
            }
        }
    };

    // agents: a voxel robot in its department's colour; it walks the aisles with a card when it worked
    const agents = {};
    const makeAgent = (a, slot) => {
        const fig = new THREE.Group();
        const body = box(0.44, 0.4, 0.3, COLOR[a.room], 0, 0.42, 0);
        const tip = box(0.08, 0.08, 0.08, '#f2c230', 0, 1.09, 0);   // red when its last run failed
        const card = box(0.3, 0.22, 0.03, '#ffffff', 0, 0.45, 0.2);
        fig.add(box(0.12, 0.22, 0.14, '#5a6573', -0.1, 0.11, 0), box(0.12, 0.22, 0.14, '#5a6573', 0.1, 0.11, 0),   // legs
            body, box(0.1, 0.32, 0.12, '#9aa59a', -0.28, 0.44, 0), box(0.1, 0.32, 0.12, '#9aa59a', 0.28, 0.44, 0),  // arms
            box(0.36, 0.28, 0.3, '#ffffff', 0, 0.78, 0),                                                          // head
            box(0.07, 0.07, 0.02, '#17202a', -0.08, 0.8, 0.16), box(0.07, 0.07, 0.02, '#17202a', 0.08, 0.8, 0.16),  // eyes
            box(0.03, 0.14, 0.03, '#5a6573', 0, 0.99, 0), tip, card);
        fig.userData = { kind: 'agent', key: a.key };
        const home = floor(AREA[a.room].bot).add(new THREE.Vector3(slot * 0.6, 0, 0));
        fig.position.copy(home);
        fig.rotation.y = FACE_CAMERA;
        scene.add(fig);
        const name = label('office-name', null, fig);
        name.e.textContent = a.name;
        return { fig, body, card, tip, home, queue: [], wait: 0, name };
    };
    // a walk from one room to a point in another: out through its door, along the aisle, in through the other door
    const route = (from, to, end) => from === to ? [end]
        : [...AREA[from].door, ...[...AREA[to].door].reverse()].map(floor).concat([end]);
    const walk = (f, from, to, end, card, wait) =>
        f.queue.push(...route(from, to, end).map((p, i, all) => ({ to: p, card, wait: i === all.length - 1 ? wait : 0 })));

    function update(prev, next) {
        for (const room of next.rooms) {
            const sign = signs[room.key];
            if (!sign) continue;
            sign.e.replaceChildren(el('strong', { textContent: room.name }), ` ${room.open}`);
            sign.e.title = room.work;
        }
        showPile(next.rooms.find(r => r.key === 'approvals')?.open ?? 0);
        const sig = JSON.stringify(next.people);
        if (sig !== peopleSig) { peopleSig = sig; showPeople(next.people); }

        const perRoom = {};
        next.agents.forEach(a => {
            if (!AREA[a.room] || !AREA[a.dataRoom]) return;
            perRoom[a.room] = (perRoom[a.room] ?? -1) + 1;
            const f = agents[a.key] ??= makeAgent(a, perRoom[a.room]);
            f.body.material = mat(a.state === 'paused' ? '#d4d9d2' : COLOR[a.room]);
            f.tip.material = mat(a.state === 'failing' ? '#c0392b' : '#f2c230');
            const before = prev?.agents.find(x => x.key === a.key);
            const ran = before && a.lastRunAt && a.lastRunAt !== before.lastRunAt;
            if ((a.state === 'running' || ran) && f.queue.length === 0) {
                walk(f, a.room, a.dataRoom, floor(AREA[a.dataRoom].work ?? AREA[a.dataRoom].bot), true, 1.2);
                let at = a.dataRoom;
                if (before && a.pending > before.pending) { walk(f, at, 'approvals', floor(AREA.approvals.bot), true, 0.6); at = 'approvals'; }
                walk(f, at, a.room, f.home, false, 0);
            }
        });
    }

    // click: an agent or person opens their panel; anywhere else, the room with a chair, robot or sign nearest (< 2.5 units)
    const ray = new THREE.Raycaster(), pointer = new THREE.Vector2();
    renderer.domElement.addEventListener('click', e => {
        const r = renderer.domElement.getBoundingClientRect();
        pointer.set((e.clientX - r.left) / r.width * 2 - 1, -((e.clientY - r.top) / r.height) * 2 + 1);
        ray.setFromCamera(pointer, camera);
        const hit = ray.intersectObjects(scene.children, true)[0];
        if (!hit) return;
        let o = hit.object;
        while (o && !o.userData.kind) o = o.parent;
        if (o) return select(o.userData.kind, o.userData.key);
        const near = Object.keys(signs).map(key => {
            const a = AREA[key];
            return [key, Math.min(...[a.sign, a.bot, ...a.people].map(([x, z]) => Math.hypot(hit.point.x - x, hit.point.z - z)))];
        }).sort((a, b) => a[1] - b[1])[0];
        if (near && near[1] < 2.5) select('room', near[0]);
    });

    // size: the whole floor fits, whatever the stage's width
    const resize = () => {
        const w = stage.clientWidth, h = stage.clientHeight;
        if (!w || !h) return;
        renderer.setSize(w, h, false);
        const aspect = w / h, halfH = Math.max(5.2, 7.8 / aspect);   // the 10 x 10 floor seen from a corner
        Object.assign(camera, { left: -halfH * aspect, right: halfH * aspect, top: halfH, bottom: -halfH });
        camera.updateProjectionMatrix();
    };
    new ResizeObserver(resize).observe(stage);
    resize();

    const v = new THREE.Vector3();
    let last = performance.now();
    renderer.setAnimationLoop(now => {
        const dt = Math.min((now - last) / 1000, 0.1), t = now / 1000;
        last = now;
        if (!stage.clientWidth) return;   // stage hidden (window made narrow): nothing to draw
        for (const f of Object.values(agents)) {
            const step = f.queue[0];
            f.card.visible = !!step?.card;
            f.fig.position.y = 0;
            if (!step) { f.fig.rotation.y = FACE_CAMERA; continue; }
            const d = v.copy(step.to).sub(f.fig.position).setY(0);
            if (d.length() > 0.03) {
                f.fig.rotation.y = Math.atan2(d.x, d.z);
                f.fig.position.add(d.setLength(Math.min(d.length(), 1.4 * dt)));
                f.fig.position.y = Math.abs(Math.sin(t * 10)) * 0.04;   // a little walk
            } else if ((f.wait += dt) >= step.wait) {
                f.wait = 0;
                f.queue.shift();
            }
        }
        const w = stage.clientWidth, h = stage.clientHeight;
        for (const l of labels) {
            v.copy(l.follow ? l.follow.position : l.pos);
            if (l.follow) v.y = -0.1;
            v.project(camera);
            l.e.style.left = `${(v.x + 1) / 2 * w}px`;
            l.e.style.top = `${(1 - v.y) / 2 * h}px`;
        }
        renderer.render(scene, camera);
    });
    return { update };
}

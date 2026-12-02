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
            starting3d = start3d(state).then(s => { scene3d = s; s?.update(null, state); }, () => { stage.hidden = true; });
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
const linkButton = (text, kind, key) => {
    const b = el('button', { type: 'button', className: 'linkish', textContent: text, onclick: () => select(kind, key) });
    Object.assign(b.dataset, { kind, key });   // dataset itself is read-only: fill it, don't replace it
    return b;
};
const stateText = a => el('span', { className: `state-${a.state}`, textContent: WORDS[a.state] ?? a.state });

// rebuild a box; a button focused inside it gets the focus back (keyboard users don't lose their place)
function keepFocus(box, kids) {
    const a = document.activeElement, focused = box.contains(a) && a.dataset.key ? { ...a.dataset } : null;
    box.replaceChildren(...kids);
    if (focused) box.querySelector(`[data-kind="${focused.kind}"][data-key="${CSS.escape(focused.key)}"]`)?.focus();
}

function renderList() {
    const sig = JSON.stringify([state.rooms, state.people, state.agents.map(a => [a.key, a.state, a.room])]);
    if (sig === listSig) return;   // unchanged: keep the DOM (and the keyboard focus) as it is
    listSig = sig;
    keepFocus(list, state.rooms.map(room => {
        const people = state.people.filter(p => p.room === room.key);
        const agents = state.agents.filter(a => a.room === room.key);
        const key = el('span', { className: 'key' });
        key.style.background = COLOR[room.key];
        return el('li', {}, key, linkButton(room.name, 'room', room.key), ` ${room.work}`,
            people.length + agents.length > 0 && el('ul', {},
                ...people.map(p => el('li', { textContent: p.waiting ? `${p.name}: ${plural(p.waiting, 'approval', 'approvals')} waiting` : p.name })),
                ...agents.map(a => el('li', {}, linkButton(a.name, 'agent', a.key), ': ', stateText(a)))));
    }));
}

function select(kind, key) {
    selected = { kind, key };
    panelSig = '';
    renderPanel();
}

function renderPanel() {
    if (!selected || !state) return;
    const thing = (selected.kind === 'room' ? state.rooms : state.agents).find(x => x.key === selected.key);
    const here = x => x.room === selected.key;
    const inRoom = selected.kind === 'room' && [state.people.filter(here), state.agents.filter(here).map(a => [a.name, a.state])];
    const sig = JSON.stringify([selected, thing, inRoom]);   // only what this panel shows
    if (sig === panelSig) return;   // aria-live: only announce real changes
    panelSig = sig;
    const kids = !thing ? [el('p', { textContent: 'This is no longer in the office.' })]
        : selected.kind === 'room' ? roomPanel(thing) : agentPanel(thing);
    keepFocus(panel, [el('h2', { id: 'panel-title', className: 'small muted', textContent: 'Details' }), ...kids.filter(Boolean)]);
}

function roomPanel(room) {
    const people = state.people.filter(p => p.room === room.key);
    const agents = state.agents.filter(a => a.room === room.key);
    return [
        el('h3', { textContent: room.name }),
        el('p', { textContent: room.work }),
        people.length > 0 && el('p', { textContent: `People: ${people.map(p => p.name).join(', ')}` }),
        agents.length > 0 && el('ul', {}, ...agents.map(a => el('li', {}, linkButton(a.name, 'agent', a.key), ': ', stateText(a)))),
        room.link && el('p', {}, el('a', { href: room.link, textContent: `Open ${room.link.split('/').pop()}` })),   // the page's name
    ];
}

function agentPanel(a) {
    const approvals = state.rooms.find(r => r.key === 'approvals')?.link;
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
async function start3d(first) {
    const THREE = await import('/lib/three/three.module.js');      // fails (offline, blocked): the caller hides the stage
    let renderer;
    try { renderer = new THREE.WebGLRenderer({ antialias: true, alpha: true }); }
    catch { stage.hidden = true; return null; }                     // no WebGL: the list stays
    renderer.setPixelRatio(Math.min(devicePixelRatio, 2));
    stage.prepend(renderer.domElement);

    const scene = new THREE.Scene();
    const camera = new THREE.OrthographicCamera();
    camera.position.set(0, 22, 24);   // a 3/4 view from the front: rows of rooms, back walls behind the desks
    camera.lookAt(0, 0.6, 0);
    scene.add(new THREE.HemisphereLight(0xffffff, 0xd9ddd6, 2.4));
    const sun = new THREE.DirectionalLight(0xffffff, 1.2);
    sun.position.set(8, 20, 12);
    scene.add(sun);

    // one material per colour and one geometry per size, shared: redrawing never makes new GPU buffers
    const materials = {}, boxes = {};
    const mat = color => (materials[color] ??= new THREE.MeshLambertMaterial({ color }));
    const box = (w, h, d, color, x, y, z) => {
        const m = new THREE.Mesh(boxes[`${w} ${h} ${d}`] ??= new THREE.BoxGeometry(w, h, d), mat(color));
        m.position.set(x, y, z);
        return m;
    };

    // floor plan: 4 rooms per row, in the server's order
    const W = 8, D = 6, GAP = 1;
    const at = {};
    const labels = [];
    const label = (className, pos, follow) => {
        const e = el('div', { className: `office-label ${className}` });
        labelsBox.append(e);
        const l = { e, pos, follow };
        labels.push(l);
        return l;
    };
    first.rooms.forEach((room, i) => {
        const x = (i % 4 - 1.5) * (W + GAP), z = (Math.floor(i / 4) - 0.5) * (D + GAP);
        at[room.key] = { x, z };
        const floor = box(W, 0.2, D, '#f6f7f4', x, -0.1, z);
        floor.userData = { kind: 'room', key: room.key };
        scene.add(floor,
            box(W, 0.24, 0.6, COLOR[room.key], x, -0.08, z - D / 2 + 0.3),          // the department's colour band
            box(W, 1.1, 0.15, '#e3e7e1', x, 0.55, z - D / 2),                        // back wall
            box(0.15, 0.5, D, '#e3e7e1', x - W / 2, 0.25, z),                        // low side wall
            box(2.6, 0.75, 1, '#d9ddd6', x - 1.4, 0.375, z - 1.7),                   // desk
            box(0.9, 0.55, 0.08, '#17202a', x - 1.4, 1.05, z - 2));                  // screen
        at[room.key].sign = label('', new THREE.Vector3(x - W / 2 + 1.6, 1.9, z - D / 2));
    });
    const spot = (room, dx, dz) => new THREE.Vector3(at[room].x + dx, 0, at[room].z + dz);

    // the pile of proposals on the Approvals desk
    const pile = new THREE.Group();
    scene.add(pile);
    let pileSize = -1;
    const showPile = n => {
        if (n === pileSize) return;
        pileSize = n;
        pile.clear();
        for (let i = 0; i < Math.min(n, 12); i++)
            pile.add(box(0.7, 0.05, 0.5, i % 2 ? '#ffffff' : '#f6f7f4', at.approvals.x - 1.4 + (i % 3) * 0.05, 0.78 + i * 0.06, at.approvals.z - 1.7));
    };

    // people: a figure at their room's desk, with a badge for the approvals waiting for them
    const people = new THREE.Group();
    scene.add(people);
    let peopleLabels = [], peopleSig = '';
    const bodyShape = new THREE.CylinderGeometry(0.3, 0.38, 1.1, 10), headShape = new THREE.SphereGeometry(0.27, 12, 8);
    const showPeople = list => {
        people.clear();
        peopleLabels.forEach(l => { l.e.remove(); labels.splice(labels.indexOf(l), 1); });
        peopleLabels = [];
        const perRoom = {};
        for (const p of list) {
            const n = perRoom[p.room] = (perRoom[p.room] ?? 0) + 1;
            const pos = spot(p.room, -3.6 + n * 1.5, -0.6);
            const fig = new THREE.Group();
            fig.add(new THREE.Mesh(bodyShape, mat('#5a6573')));
            fig.children[0].position.y = 0.55;
            const head = new THREE.Mesh(headShape, mat('#eef1ec'));
            head.position.y = 1.35;
            fig.add(head);
            fig.position.copy(pos);
            fig.scale.setScalar(1.3);
            fig.userData = { kind: 'room', key: p.room };
            people.add(fig);
            if (p.waiting > 0) {   // names are in the list and the panel; here only the number waiting for them
                const badge = label('office-badge', pos.clone().setY(2.5));
                badge.e.textContent = String(p.waiting);
                peopleLabels.push(badge);
            }
        }
    };

    // agents: a small robot in its department's colour; it walks with a card when it worked
    const agents = {};
    const makeAgent = (a, slot) => {
        const fig = new THREE.Group();
        const body = box(0.75, 0.8, 0.5, COLOR[a.room], 0, 0.55, 0);
        const head = box(0.6, 0.45, 0.45, '#ffffff', 0, 1.2, 0);
        const eyes = [-0.13, 0.13].map(dx => box(0.08, 0.08, 0.02, '#17202a', dx, 1.24, 0.23));
        const card = box(0.55, 0.38, 0.05, COLOR[a.room], 0, 0.75, 0.4);
        const marker = new THREE.Mesh(new THREE.SphereGeometry(0.18, 10, 8), mat('#c0392b'));
        marker.position.y = 1.85;
        fig.add(body, head, ...eyes, card, marker);
        fig.userData = { kind: 'agent', key: a.key };
        fig.scale.setScalar(1.3);
        const home = spot(a.room, 2.4 + slot * 1.3, 1.3);
        fig.position.copy(home);
        scene.add(fig);
        const name = label('office-name', null, fig);
        name.e.textContent = a.name;
        return { fig, body, card, marker, home, queue: [], wait: 0, name };
    };

    function update(prev, next) {
        for (const room of next.rooms) {
            const sign = at[room.key]?.sign;
            if (!sign) continue;
            sign.e.replaceChildren(el('strong', { textContent: room.name }), ` ${room.open}`);
            sign.e.title = room.work;
        }
        showPile(next.rooms.find(r => r.key === 'approvals')?.open ?? 0);
        const sig = JSON.stringify(next.people);
        if (sig !== peopleSig) { peopleSig = sig; showPeople(next.people); }

        next.agents.forEach((a, i) => {
            const fig = agents[a.key] ??= makeAgent(a, i);
            fig.body.material = mat(a.state === 'paused' ? '#d4d9d2' : COLOR[a.room]);
            fig.marker.visible = a.state === 'failing';
            const before = prev?.agents.find(x => x.key === a.key);
            const ran = before && a.lastRunAt && a.lastRunAt !== before.lastRunAt;
            if ((a.state === 'running' || ran) && fig.queue.length === 0) {
                fig.queue.push({ to: spot(a.dataRoom, 1.5, 0.6), card: true, wait: 1.2 });
                if (before && a.pending > before.pending) fig.queue.push({ to: spot('approvals', -0.6, -0.8), card: true, drop: true, wait: 0.6 });
                fig.queue.push({ to: fig.home, card: false, wait: 0 });
            }
        });
    }

    // click: the room or agent under the pointer opens the side panel
    const ray = new THREE.Raycaster(), pointer = new THREE.Vector2();
    renderer.domElement.addEventListener('click', e => {
        const r = renderer.domElement.getBoundingClientRect();
        pointer.set((e.clientX - r.left) / r.width * 2 - 1, -((e.clientY - r.top) / r.height) * 2 + 1);
        ray.setFromCamera(pointer, camera);
        for (const hit of ray.intersectObjects(scene.children, true)) {
            let o = hit.object;
            while (o && !o.userData.kind) o = o.parent;
            if (o) { select(o.userData.kind, o.userData.key); break; }
        }
    });

    // size: the whole floor fits, whatever the stage's width
    const resize = () => {
        const w = stage.clientWidth, h = stage.clientHeight;
        if (!w || !h) return;
        renderer.setSize(w, h, false);
        const aspect = w / h, halfH = Math.max(7.2, 19.4 / aspect);   // the 4 x 2 rooms always fit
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
            if (!step) { f.body.position.y = 0.55; continue; }
            const d = v.copy(step.to).sub(f.fig.position).setY(0);
            if (d.length() > 0.05) {
                f.fig.rotation.y = Math.atan2(d.x, d.z);
                f.fig.position.add(d.setLength(Math.min(d.length(), 3.5 * dt)));
                f.body.position.y = 0.55 + Math.abs(Math.sin(t * 10)) * 0.06;   // a little walk
            } else if ((f.wait += dt) >= step.wait) {
                f.wait = 0;
                f.queue.shift();
            }
        }
        const w = stage.clientWidth, h = stage.clientHeight;
        for (const l of labels) {
            v.copy(l.follow ? l.follow.position : l.pos);
            if (l.follow) v.y = -0.2;
            v.project(camera);
            l.e.style.left = `${(v.x + 1) / 2 * w}px`;
            l.e.style.top = `${(1 - v.y) / 2 * h}px`;
        }
        renderer.render(scene, camera);
    });
    return { update };
}

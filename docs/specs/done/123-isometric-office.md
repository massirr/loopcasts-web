# Office looks like a real office: isometric model, voxel staff, robot agents  (#123)
Status: done · Area: ui · Tests: full suite

## Goal
The live office (#105) is drawn as plain boxes. It now gets a real office floor: the "Isometric office" model
(Companion_Cube, CC-BY-4.0) with small voxel people and robot agents drawn in code. Same live data, so the weekly demo
shows at a glance who and what works where.
As LoopCasts staff, I want the office page to look like a real office floor, so that I see who and what is working where.

## Acceptance criteria
1. [x] Given Admin › Office loads, then the 3D view shows the isometric office model, with a credit line (author, licence, link) on the page and in the repo.
2. [x] Each department sits in its own part of the model: reception counter = Reception, meeting room = Approvals, desk groups = Support/Content/Marketing, glass office = Finance, closed office = IT, the double desk at the back = Coder.
3. [x] People are voxel figures and agents are robot figures, all drawn in code (no outside figure models).
4. [x] Live counts, clicks on a room or figure, and the accessible list work as before (#105).
5. [x] The model file is ≤ 3.5 MB (F1 allows 165 MB a day of outgoing traffic, so about 50 first visits).
6. [x] Phones, reduced motion and no WebGL still get the list only; a model that fails to load falls back to the list.
7. [x] Tests cover the vendored files (model size, credit on page and in the repo, three.js add-ons listed in its README, the import map) and the room → model area map.

## Affected code
- `wwwroot/js/office.js` (3D part rewritten: model, `AREA`, voxel people and robots, aisle walks), `Pages/Admin/Office.cshtml` (+ `.css`: credit, loading line, 3/2 stage)
- `Pages/Shared/_Layout.cshtml` + `Pages/Admin/_AdminLayout.cshtml`: new section `Head` (the import map must come before any module script)
- `wwwroot/models/isometric-office.glb` + `README.md` (credit, source, how it was slimmed) (new)
- `wwwroot/lib/three/addons/`: GLTFLoader, BufferGeometryUtils, SkeletonUtils, meshopt decoder from three 0.187.0 (new; README updated)
- `Services/Office.cs`: unchanged
- Migration: none · Security: page stays Admin/department-only; no new data in the JSON

## Out of scope
- New data, rooms or agents; animation beyond a small idle bob; the model's own furniture labels.

## Reviews
- Reviewer (business): criteria 1–7 met by the diff and tests; room placement (2) is hand-measured. Fixed: the `AREA` test now also checks `people`, `bot` and `door` per room. Left: none (a first visit is ~3.3 MB with brotli three.js, so ~50 visits holds).
- Reviewer (security): nothing blocking; the model is public and fixed, no new data, Admin authz unchanged. Left: the .glb is downloadable without login and costs 3 MB of F1 traffic each time; not pre-compressed at publish (the csproj change was not approved).
- Reviewer (UX): list stays the accessible version; phones, reduced motion, no WebGL and a failed load fall back to it. Fixed: "Loading the office…" while the model loads; an error in the first draw now hides the stage too. Left: no message when the stage hides after a failure (the list is there).

## Notes
- Decisions by Koze: use the real Sketchfab model ("Use the real model (Recommended)"); slim it with gltf-transform via npx, dev-only ("Slim it with npx (Recommended)"); Voxel Office Workers has no licence, so the figures are drawn in code; three.js stays at the vendored version.
- Source: https://sketchfab.com/3d-models/isometric-office-d31464eed8044190911b221648aca432
- Decisions while building: one glass office (Finance) and one closed office (IT), not two glass offices; the import map sits in `<head>` via `<!script>` (.NET's ScriptTagHelper takes over `<script type="importmap">` and drops the type); signs and robot spots were fitted with a small overlap check so no label covers a figure.
- Tests: `OfficeTests.EveryRoom_HasAPlaceInTheModel`, `OfficeTests.Model_CreditedAndSmall_AddOnsVendored` (2 new; 460 total green). By hand: clicks (robot, counter, table, desk, person), fake run walks the aisles, blocked .glb → list only, 360px and reduced motion → no three.js/model download.

## Manual check
- `http://localhost:5180/Admin/Office` (as Marieke) → the office model with figures per department; counts match the list.
- Click a figure → its panel opens as before; Tab through the list → same links.
- Width 360px → only the list. DevTools, block the .glb → list only, no console error loop.

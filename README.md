# Mesh Simplification - Touma Fork

A fork of [**Meshia Mesh Simplification** by Ram.Type-0](https://github.com/RamType0/Meshia.MeshSimplification), a Burst-accelerated mesh simplification tool/library for Unity and VRChat.

This fork keeps the original fast, asynchronous Job System + Burst core and adds **appearance-preserving** options aimed at avatar optimization: reducing texture distortion, suppressing self-intersection (clip-through), and keeping material / UV boundaries intact — plus a live "actual resulting triangle count" readout in the cascading avatar UI.

All original credit goes to Ram.Type-0. See the [original repository](https://github.com/RamType0/Meshia.MeshSimplification) and [documentation](https://ramtype0.github.io/Meshia.MeshSimplification/).

- [English](#english)
- [繁體中文](#繁體中文)
- [日本語](#日本語)

---

## English

### What this fork adds

The simplifier was reworked using a visual evaluation loop (rendering original vs. simplified faces, bodies and outfits, including expressions and bent poses):

- **Double precision error metric.** Avatar meshes sit ~1 m from their origin, where the original single-precision quadric error was mostly rounding noise. This alone removed the lip spikes and eye artifacts seen on faces.
- **Welded seams.** Vertices split by UV seams or hard normals are kept together, so seams never crack open (no more holes on bodies at low triangle counts).
- **Real borders only.** Border protection applies to true openings (hems, cuffs, cut-outs), using boundary planes that keep their shape while still allowing simplification along them.
- **Layer-aware clipping avoidance** (cascading component). Where a mesh lies within a few millimeters of another layer (skin under a tight top), simplification is limited to a fraction of the gap, so skin and inner clothes do not poke through.
- **Correct blend shape normals** after merging (they used to be normalized like unit vectors).

#### Options

| Option | Default | Use |
| --- | --- | --- |
| **Preserve Texture Mapping** | On | Keeps textures, prints and logos from stretching (UV in the error metric). Recommended for everything. |
| **Preserve Border Edges** | Off | Locks open edges such as hems, cuffs and cut-outs. Hands and fingers are protected by the per-bone list regardless. |
| **Preserve Small Parts** | Off | Keeps small separate parts round: metal eyelets, rings, buttons, rivets. Turn it on for garments with small hardware; it wastes triangles on meshes whose small parts do not matter (teeth inside a face). |
| **Preserve Shading** | Off | Keeps the reflections of glossy or metallic parts (gold straps, trims) by also preserving their normals; without it even a light reduction can make their highlights wobble. It costs shape accuracy, so leave it off for faces, bodies and hair, and for parts that carry small metal hardware (a leather corset with eyelets: the rings turned octagonal). Helps at mild reductions (about 70–90% kept), not at aggressive ones. |
| **Avoid Clipping Between Layers** (cascading component) | On | See above. Very tight garments may keep a few more triangles than requested. |

Rarely needed settings (UV error weight, normal flip threshold, surface curvature, barycentric interpolation, optimal position constraint) are under **Advanced**. *Smart Link* and *Preserve UV Seams* were retired: in tests they tore mouth corners and wasted the budget, and seams are now welded by the simplifier itself. Material boundaries are always preserved.

#### Tuning guide

- **Faces:** most creators leave the face unreduced. If you do reduce it, about half the triangles with the defaults keeps expressions intact.
- **Clothing:** keep *Preserve Texture Mapping* on. Large garments usually survive 15–35% of their triangles; turn on *Preserve Small Parts* for corsets, belts with eyelets and similar hardware.
- **Hair:** strands are thin; keep a larger share (about half) than clothing.
- **Small accessories:** little to gain; round parts turn into polygons quickly.

#### Cascading avatar UI: actual triangle count

In the **Avatar Mesh Simplification - Touma Fork**, each renderer row's numeric field shows the **actual resulting triangle count** from the NDMF preview (not just the requested target). If a preserve option keeps the result above your target — e.g. you ask for `0` but it can only reach `12345` — the field shows the real value and highlights it. The field stays editable: focus it to type an exact target.

> Requires NDMF preview to be enabled (the same preview that powers the total count).

### Installation (new users)

#### Requirements

- **Unity 2022.3** and the VRChat SDK.
- **NDMF** (`nadena.dev.ndmf`) — **required**. It drives the non-destructive build and the EditMode preview.
- **Modular Avatar** (`nadena.dev.modular-avatar`) — **required** for the cascading *Avatar Mesh Simplification - Touma Fork* component, which is compiled only when Modular Avatar is present.
- **CL4EE** (`com.anatawa12.custom-localization-for-editor-extension`) — nothing to do: the Touma VPM listing carries this dependency, so VCC / ALCOM resolves it for you.

NDMF and Modular Avatar are already present in essentially every modern VRChat avatar project. Installing this package into a project without them is not supported.

Add the **Touma VPM** repository to VCC or ALCOM, then add the package to your project.

[![Add to VCC / ALCOM](https://img.shields.io/badge/Add%20to%20VCC%20%2F%20ALCOM-Touma%20VPM-2188FF?style=for-the-badge)](https://touma-tw.github.io/vpm/)

- VPM repository: `https://touma-tw.github.io/vpm/index.json`
- Listing page (with an Add to VCC button): https://touma-tw.github.io/vpm/

This fork is an **independent package** (`com.touma.meshia-simplification`) with its own namespace and asset GUIDs. It does **not** override or conflict with the original Meshia package, and the two can even be installed from separate VPM repositories at the same time.

### Migrating from the original Meshia (or an earlier build of this fork)

Earlier builds of this fork were distributed under the original `com.ramtype0.meshia.mesh-simplification` id. If you used that build, or the original Meshia, a built-in tool copies your component settings onto this fork's components:

1. **Keep the old package installed** and add `com.touma.meshia-simplification` next to it (they coexist).
2. Select a GameObject that carries an old component — a **"Migrate to Touma Fork"** button appears at the top of its Inspector; click it. To convert a whole avatar at once, use **Tools ▸ Mesh Simplification - Touma Fork ▸ Migrate old settings (selected hierarchy)** on the avatar root. Each old component is replaced in place by its new equivalent, keeping its settings.
3. When everything looks correct, **uninstall the old package**.

> Migration must run while the old package is still installed — the old components have to be loadable, not shown as "missing script".

### How to use

#### NDMF integration

Attach `MeshSimplifier` to your models (or use the *Avatar Mesh Simplification - Touma Fork* for whole avatars). You can preview the result in EditMode.

#### Use from C#

```csharp
using Touma.MeshSimplification;

Mesh simplifiedMesh = new();

// Asynchronous API
await MeshSimplifier.SimplifyAsync(originalMesh, target, options, simplifiedMesh);

// Synchronous API
MeshSimplifier.Simplify(originalMesh, target, options, simplifiedMesh);
```

`options` defaults to the appearance-preserving configuration via `MeshSimplifierOptions.Default`.

---

## 繁體中文

這是 [Ram.Type-0 的 Meshia Mesh Simplification](https://github.com/RamType0/Meshia.MeshSimplification) 的 fork。保留原本 Unity Job System + Burst 的高速非同步核心，新增以 **外觀保真** 為目標的選項（主要針對 VRChat 角色）：降低貼圖變形、抑制穿模、保留材質與 UV 邊界，並在 Cascading 介面即時顯示每個物件的實際面數。

### 這個 fork 新增了什麼

減面演算法是透過「視覺評估迴圈」重新調整的(把原始與減面後的臉、身體、衣服渲染出來比對,包含表情與彎曲姿勢):

- **雙精度誤差計算**:avatar 的 mesh 通常離原點約 1 公尺,原版的單精度誤差在那裡幾乎只剩捨入噪音。光是這點就消除了臉部嘴唇的尖刺與眼睛的破綻。
- **接縫焊接**:因 UV 接縫或硬邊而分裂的頂點會一起移動,接縫不再裂開(低面數時身體不再出現破洞)。
- **只保護真正的邊界**:邊界保護只作用在真正的開口(下襬、袖口、挖空處),並使用邊界平面約束,保持形狀的同時仍可沿邊界減面。
- **避免層間穿模**(Cascading 元件):物件與其他層相距幾公釐內的區域,減面造成的偏移會被限制在間隙的一部分內,皮膚或內層衣物不會穿出。
- **修正合併後的 blendshape 法線**(原本被當成單位向量正規化)。

#### 選項

| 選項 | 預設 | 用途 |
| --- | --- | --- |
| **Preserve Texture Mapping** | 開 | 避免貼圖、印花、logo 被拉扯(把 UV 納入誤差)。建議一律開啟。 |
| **Preserve Border Edges** | 關 | 鎖住下襬、袖口、挖空處等開放邊緣。手與手指由「依骨骼保護清單」保護,與此選項無關。 |
| **Preserve Small Parts** | 關 | 讓金屬雞眼扣、環、鈕扣、鉚釘等小零件保持圓滑。有小金屬配件的衣服再開;小零件不重要的 mesh(例如臉裡的牙齒)會浪費面數。 |
| **Preserve Shading** | 關 | 一併保留法線,讓金色背帶、飾邊等有光澤或金屬感的部位維持原本的反光;不開時即使只減一點,反光也可能變得歪扭。會犧牲形狀精度,臉、身體、頭髮,以及帶有小金屬配件的部位(例如有雞眼扣的皮革馬甲,開了反而讓金屬環變八角形)請保持關閉。適合輕度減面(保留約 70–90%),大幅減面時幫助不大。 |
| **Avoid Clipping Between Layers**(Cascading 元件) | 開 | 見上方說明。非常貼身的衣物可能會比目標多留一些面數。 |

較少用到的設定(UV 誤差權重、法線翻轉門檻、表面曲率、重心座標內插、最佳位置限制)收在 **Advanced**。*Smart Link* 與 *Preserve UV Seams* 已停用:實測會撕裂嘴角、浪費面數,而接縫現在由減面器本身焊接。材質邊界一律保留。

#### 調參指南

- **臉**:多數人臉部不減面。若要減,用預設值保留約一半面數,表情仍能維持。
- **衣服**:保持 *Preserve Texture Mapping* 開啟。大件衣服通常保留 15–35% 面數仍可接受;馬甲、有雞眼扣的皮帶等有小配件的衣物請開 *Preserve Small Parts*。
- **頭髮**:髮束很細,建議保留比衣服高的比例(約一半)。
- **小配件**:可省的面數少,圓形零件很快就會變成多邊形。

#### Cascading 介面：實際面數

在 **Avatar Mesh Simplification - Touma Fork** 的清單中，每個 renderer 那一列的數字欄位會顯示 NDMF preview 的**實際簡化面數**（而非只是你要求的目標）。若保留選項讓結果降不到目標——例如你設 `0` 但只能到 `12345`——欄位會顯示實際值並標色提醒。欄位仍可編輯：點進去即可直接輸入目標。需開啟 NDMF preview。

### 安裝（新使用者）

#### 需求環境

- **Unity 2022.3** 與 VRChat SDK。
- **NDMF**（`nadena.dev.ndmf`）—— **必要**。非破壞性建置與 EditMode 預覽都靠它。
- **Modular Avatar**（`nadena.dev.modular-avatar`）—— 使用 Cascading 的 *Avatar Mesh Simplification - Touma Fork* 元件時**必要**；該元件只有在專案裝了 Modular Avatar 時才會被編譯出來。
- **CL4EE**（`com.anatawa12.custom-localization-for-editor-extension`）—— 不必手動處理：Touma VPM listing 已內含這個相依套件，VCC / ALCOM 會自動一併安裝。

現在的 VRChat 角色專案基本上都已經裝了 NDMF 與 Modular Avatar。本套件不支援安裝在沒有它們的專案。

在 VCC 或 ALCOM 加入 **Touma VPM** repository，再把套件加進你的專案。

[![Add to VCC / ALCOM](https://img.shields.io/badge/Add%20to%20VCC%20%2F%20ALCOM-Touma%20VPM-2188FF?style=for-the-badge)](https://touma-tw.github.io/vpm/)

- VPM repository：`https://touma-tw.github.io/vpm/index.json`
- Listing 網頁（內含 Add to VCC 按鈕）：https://touma-tw.github.io/vpm/

本 fork 是**獨立套件**（`com.touma.meshia-simplification`），有自己的 namespace 與資產 GUID，**不會覆蓋或衝突**原版 Meshia，兩者甚至可以從不同 VPM repo 同時安裝。

### 從原版 Meshia（或本 fork 的舊版）遷移

本 fork 早期版本是用原版 id `com.ramtype0.meshia.mesh-simplification` 發佈的。如果你用的是那個版本、或原版 Meshia，內建工具可把你的元件設定搬到本 fork 的新元件上：

1. **先保留舊套件**，再把 `com.touma.meshia-simplification` 一起裝上（可並存）。
2. 選取掛著舊元件的物件——它的 Inspector 最上方會出現 **「Migrate to Touma Fork」** 按鈕，點下去即可。要一次處理整個 avatar，對 avatar 根物件使用 **Tools ▸ Mesh Simplification - Touma Fork ▸ Migrate old settings (selected hierarchy)**。每個舊元件都會原地換成對應的新元件並保留設定。
3. 確認一切正常後，**移除舊套件**。

> 遷移必須在舊套件仍安裝的狀態下進行——舊元件要能載入，不能是「missing script」。

---

## 日本語

これは [Ram.Type-0 氏の Meshia Mesh Simplification](https://github.com/RamType0/Meshia.MeshSimplification) のフォークです。Unity Job System + Burst による高速・非同期処理の本体はそのままに、**見た目を保つ**ためのオプション（主に VRChat アバター向け）を追加しています。テクスチャの歪みの軽減、自己交差（メッシュの突き抜け）の抑制、マテリアル／UV 境界の保持に加え、Cascading UI に「実際の三角形数」表示を追加しました。

オリジナルの功績はすべて Ram.Type-0 氏に帰属します。[オリジナルのリポジトリ](https://github.com/RamType0/Meshia.MeshSimplification)・[ドキュメント](https://ramtype0.github.io/Meshia.MeshSimplification/)もご覧ください。

### このフォークで追加された機能

簡略化アルゴリズムは、元のメッシュと簡略化後のメッシュ(顔・体・衣装、表情や関節を曲げたポーズを含む)をレンダリングして比較する評価ループで作り直しました。

- **倍精度の誤差計算**:アバターのメッシュは原点から約1 mの位置にあり、元の単精度の誤差計算ではほぼ丸め誤差だけになっていました。これだけで顔の唇のトゲや目の破綻が解消されました。
- **継ぎ目の溶接**:UVの継ぎ目やハードエッジで分割された頂点を一緒に動かすため、継ぎ目が割れなくなりました(低ポリでも体に穴が開きません)。
- **本当の縁だけを保護**:縁の保護は裾・袖口・切り欠きなどの本当の開口部にのみ適用され、形を保ったまま縁に沿った簡略化もできる境界平面を使います。
- **レイヤー間の貫通防止**(Cascadingコンポーネント):他のレイヤーから数ミリ以内の部分では、簡略化による変位を隙間の一部に制限し、肌やインナーが突き抜けないようにします。
- **マージ後のブレンドシェイプ法線を修正**(以前は単位ベクトルのように正規化されていました)。

#### オプション

| オプション | 既定値 | 用途 |
| --- | --- | --- |
| **Preserve Texture Mapping** | オン | テクスチャ・プリント・ロゴの歪みを防ぎます(UVを誤差に含める)。常にオンを推奨。 |
| **Preserve Border Edges** | オフ | 裾・袖口・切り欠きなどの開いた縁を固定します。手と指はこの設定に関係なくボーン別リストで保護されます。 |
| **Preserve Small Parts** | オフ | 金属のハトメ・リング・ボタン・リベットなど小さなパーツの丸みを保ちます。小さな金具のある衣装で有効にしてください。小さなパーツが重要でないメッシュ(顔の中の歯など)では三角形を無駄にします。 |
| **Preserve Shading** | オフ | 法線も保持して、金色のストラップや縁取りなど光沢・金属パーツの反射を保ちます。オフだと少し減らしただけでもハイライトが歪むことがあります。形状の精度を犠牲にするため、顔・体・髪、そして小さな金具の付いたパーツ(ハトメ付きのレザーコルセットではリングが八角形になりました)ではオフのままに。軽い削減(70〜90% 程度残す)で効果があり、大幅な削減では効きません。 |
| **Avoid Clipping Between Layers**(Cascadingコンポーネント) | オン | 上記参照。非常にタイトな衣装では、目標より少し多く三角形が残ることがあります。 |

あまり使わない設定(UV誤差の重み、法線反転のしきい値、表面曲率、重心座標補間、最適位置の制限)は **Advanced** にあります。*Smart Link* と *Preserve UV Seams* は廃止しました:テストでは口角を裂き、三角形を無駄にしていました。継ぎ目は簡略化処理自体が溶接します。マテリアル境界は常に保持されます。

#### チューニングガイド

- **顔**:多くの人は顔を削減しません。削減する場合も、既定値で約半分を残せば表情は保たれます。
- **衣装**:*Preserve Texture Mapping* はオンのまま。大きな衣装は 15〜35% 程度まで減らせることが多いです。コルセットやハトメ付きベルトなど金具のある衣装は *Preserve Small Parts* をオンに。
- **髪**:毛束が細いため、衣装より多め(約半分)を残してください。
- **小物**:削減できる量が少なく、丸いパーツはすぐ多角形になります。

#### Cascading UI：実際の三角形数

**Avatar Mesh Simplification - Touma Fork** のリストでは、各 renderer の行の数値フィールドが、要求した目標値ではなく **NDMF プレビューによる実際の三角形数** を表示します。保持オプションにより目標まで下がらない場合——たとえば `0` を指定しても `12345` までしか下がらない場合——実際の値を色付きで表示します。フィールドは編集可能で、フォーカスすれば正確な目標値を入力できます。

> NDMF プレビューを有効にする必要があります（合計数を表示しているものと同じプレビューです）。

### インストール（新規ユーザー）

#### 動作要件

- **Unity 2022.3** と VRChat SDK。
- **NDMF**（`nadena.dev.ndmf`）—— **必須**。非破壊ビルドと EditMode プレビューはこれに依存します。
- **Modular Avatar**（`nadena.dev.modular-avatar`）—— Cascading の *Avatar Mesh Simplification - Touma Fork* コンポーネントには**必須**です。このコンポーネントは Modular Avatar が導入されている場合にのみコンパイルされます。
- **CL4EE**（`com.anatawa12.custom-localization-for-editor-extension`）—— 手動での対応は不要です。Touma VPM のリスティングがこの依存パッケージを含んでいるため、VCC / ALCOM が自動的に解決します。

現在の VRChat アバタープロジェクトでは NDMF と Modular Avatar はほぼ必ず導入されています。これらが無いプロジェクトへの導入はサポートしていません。

VCC または ALCOM に **Touma VPM** リポジトリを追加し、パッケージをプロジェクトに追加します。

[![Add to VCC / ALCOM](https://img.shields.io/badge/Add%20to%20VCC%20%2F%20ALCOM-Touma%20VPM-2188FF?style=for-the-badge)](https://touma-tw.github.io/vpm/)

- VPM リポジトリ：`https://touma-tw.github.io/vpm/index.json`
- リスティングページ（Add to VCC ボタンあり）：https://touma-tw.github.io/vpm/

本フォークは**独立したパッケージ**（`com.touma.meshia-simplification`）で、独自の名前空間とアセット GUID を持ちます。オリジナルの Meshia を上書き・競合することはなく、別々の VPM リポジトリから同時に導入することもできます。

### オリジナル Meshia（または本フォークの旧バージョン）からの移行

本フォークの初期バージョンは、オリジナルの id `com.ramtype0.meshia.mesh-simplification` で配布されていました。その版、またはオリジナルの Meshia を使っていた場合、内蔵ツールがコンポーネントの設定を本フォークのコンポーネントへコピーします。

1. **旧パッケージはそのまま残し**、`com.touma.meshia-simplification` を併せて導入します（共存できます）。
2. 旧コンポーネントが付いた GameObject を選択すると、Inspector の上部に **「Migrate to Touma Fork」** ボタンが表示されるのでクリックします。アバター全体を一度に変換するには、アバターのルートで **Tools ▸ Mesh Simplification - Touma Fork ▸ Migrate old settings (selected hierarchy)** を使います。各旧コンポーネントは設定を保ったまま、その場で新コンポーネントに置き換えられます。
3. すべて問題なければ、**旧パッケージをアンインストール**します。

> 移行は旧パッケージがインストールされている間に行う必要があります（旧コンポーネントが「missing script」ではなく読み込める状態であること）。

### 使い方

#### NDMF統合

`MeshSimplifier`（アバター全体には *Avatar Mesh Simplification - Touma Fork*）をモデルにアタッチします。エディターで軽量化結果をプレビューしながらパラメーターを調整できます。

#### C#から呼び出す

```csharp
using Touma.MeshSimplification;

Mesh simplifiedMesh = new();

// 非同期API
await MeshSimplifier.SimplifyAsync(originalMesh, target, options, simplifiedMesh);

// 同期API
MeshSimplifier.Simplify(originalMesh, target, options, simplifiedMesh);
```

`options` は `MeshSimplifierOptions.Default` で、見た目を保持する既定構成になります。

---

## Releasing a new version (maintainers)

1. Bump `version` in `package.json`, commit and push to `main`.
2. Actions → **Publish Release** → **Run workflow** (or push a tag equal to that version). It builds the package zip and publishes a GitHub Release.
3. The VPM listing repo (`touma-tw/vpm`) aggregates this package from its Releases.

One-time setup: Settings → Actions → General → Workflow permissions → **Read and write**.

### リリース手順（メンテナー向け）

1. `package.json` の `version` を上げて `main` にコミット＆プッシュ。
2. Actions → **Publish Release** → **Run workflow**（または同じバージョンのタグを push）。パッケージ zip をビルドし、GitHub Release を公開します。
3. VPM リスト用リポジトリ（`touma-tw/vpm`）が Releases からこのパッケージを取り込みます。

初回のみ：Settings → Actions → General → Workflow permissions を **Read and write** に設定してください。

---

## License

MIT License. Copyright (c) 2025 Ram.Type-0 (original author); fork modifications by touma-tw. See [LICENSE.md](LICENSE.md).

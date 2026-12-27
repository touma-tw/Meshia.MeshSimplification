# Mesh Simplification - Touma Fork

A fork of [**Meshia Mesh Simplification** by Ram.Type-0](https://github.com/RamType0/Meshia.MeshSimplification), a Burst-accelerated mesh simplification tool/library for Unity and VRChat.

This fork keeps the original fast, asynchronous Job System + Burst core and reworks the simplifier to **preserve appearance** on VRChat avatars: textures stay in place, seams stay closed, small hardware stays round, bent joints keep their shape and layered clothes do not clip — and the cascading avatar component predicts the uploaded triangle count.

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
- **Bent poses count.** The error is also measured with elbows, knees, wrists and fingers bent, and with the chains PhysBones move (tails, ribbons, necklaces) curled, so they keep the rings they need to bend. Hands and fingers (the per-bone list) are not reduced by default, on the body as well as on gloves, unless the rest of the mesh cannot reach the target without them. Even then the knuckles keep priority over the rest; rings, bracelets and other accessories that merely sit on them are reduced to their target.
- **Fast preview.** Moving a slider, switching an option or changing a material only recomputes what it affects, so the NDMF preview follows while you edit.
- **Layer-aware clipping avoidance** (cascading component). Where a mesh lies within a few millimeters of another layer (skin under a tight top), simplification is limited to a fraction of the gap, so skin and inner clothes do not poke through. A mesh's own back faces count too (thin ribbons, double-sided panels); for meshes that are double-sided everywhere (hair cards) this part is relaxed when the target could not be reached otherwise.
- **Blend shapes kept on** (body-fit shapes such as slim legs) are taken into account, so merges are judged on the shape that is actually displayed.
- **Triangle counts that match the upload** (cascading component). Geometry Avatar Optimizer removes later (Remove Mesh In Box / By BlendShape / By Mask) is removed before simplifying; inactive objects that an animation, a toggle or VRCFury turns on are listed and counted; objects under VRCFury *Delete During Upload* or tagged EditorOnly are left out. Outfits that Modular Avatar (Merge Armature) or VRCFury (Armature Link) merges at upload are treated in the preview as if already merged.
- **Correct blend shape normals** after merging (they used to be normalized like unit vectors).

#### Options

| Option | Default | Use |
| --- | --- | --- |
| **Preserve Texture Mapping** | On | Keeps textures, prints and logos from stretching (UV in the error metric). Recommended for everything. |
| **Preserve Patterns** | Off | For prints, stripes and logos on plain fabric: keeps the borders between the colors of the main texture smooth by spending more triangles there and fewer in plain areas. Turn it on when such borders get jagged, together with *Preserve Texture Mapping*. On meshes covered in detail it makes little difference. |
| **Preserve Border Edges** | Off | Locks open edges such as hems, cuffs and cut-outs. Hands and fingers are protected by the per-bone list regardless; accessories such as rings are only kept when this is on. |
| **Preserve Small Parts** | Off | Keeps small separate parts round: metal eyelets, rings, buttons, rivets. Turn it on for garments with small hardware; it wastes triangles on meshes whose small parts do not matter (teeth inside a face). |
| **Preserve Shading** | On | Keeps the reflections of glossy or metallic parts (gold straps, trims) in place by also measuring how far the normals turn. It helps other smoothly shaded meshes such as shoes and shirts too. On meshes made of many tiny parts (chains, beads) it makes little difference. |
| **Preserve Hair Strands** | Off | For hair meshes only. Keeps the tips and lines of strands where they are, never breaks a visible strand, and reduces strands hidden under others first, so hair can usually go to about half its triangles. The hair is simplified in the shape its blend shapes display at build time: if you switch hairstyles in game, check each of them. |
| **Avoid Clipping Between Layers** (cascading component) | On | See above. Very tight garments may keep a few more triangles than requested. |

Rarely needed settings (UV error weight, normal flip threshold, surface curvature, barycentric interpolation, optimal position constraint) are under **Advanced**. *Smart Link* and *Preserve UV Seams* were retired: in tests they tore mouth corners and wasted the budget, and seams are now welded by the simplifier itself. Material boundaries are always preserved.

#### Before and after

Left: original mesh. Middle and right: reduced to the same triangle count.

**Preserve Texture Mapping** — Textures stay in place and the skin does not crack along UV seams.

![Preserve Texture Mapping](https://raw.githubusercontent.com/touma-tw/Meshia.MeshSimplification/main/.github/images/preserve-texture-mapping.webp)

**Preserve Small Parts** — Metal eyelets stay round.

![Preserve Small Parts](https://raw.githubusercontent.com/touma-tw/Meshia.MeshSimplification/main/.github/images/preserve-small-parts.webp)

**Avoid Clipping Between Layers** — Skin does not poke through a tight top.

![Avoid Clipping Between Layers](https://raw.githubusercontent.com/touma-tw/Meshia.MeshSimplification/main/.github/images/avoid-clipping-between-layers.webp)

**Preserve Shading** — Reflections on glossy and metallic parts keep their place and shape (option off / on).

![Preserve Shading](https://raw.githubusercontent.com/touma-tw/Meshia.MeshSimplification/main/.github/images/preserve-shading.webp)

**Preserve Hair Strands** — Thin curved locks keep their length and curve.

![Preserve Hair Strands](https://raw.githubusercontent.com/touma-tw/Meshia.MeshSimplification/main/.github/images/preserve-hair-strands.webp)

**PhysBone parts (4.3.0)** — A tail bends with its PhysBones instead of turning into flat sheets.

![PhysBone parts (4.3.0)](https://raw.githubusercontent.com/touma-tw/Meshia.MeshSimplification/main/.github/images/physbone-parts.webp)

**Tight layers (4.3.0)** — Skin does not poke through tight stockings.

![Tight layers (4.3.0)](https://raw.githubusercontent.com/touma-tw/Meshia.MeshSimplification/main/.github/images/tight-layers.webp)

**Fine jewelry (4.3.0)** — Small chain links do not go missing.

![Fine jewelry (4.3.0)](https://raw.githubusercontent.com/touma-tw/Meshia.MeshSimplification/main/.github/images/fine-jewelry.webp)

#### Tuning guide

- **Faces:** most creators leave the face unreduced. If you do reduce it, about half the triangles with the defaults keeps expressions intact.
- **Body:** reducing by more than about 40% (keeping less than ~60%) starts to show.
- **Clothing:** keep *Preserve Texture Mapping* on. Large garments usually survive 15–35% of their triangles; turn on *Preserve Small Parts* for corsets, belts with eyelets and similar hardware, and *Preserve Patterns* when stripes or prints get jagged. Bodysuits and gloves that include the hands need a higher target: the hands alone can take 4,500 triangles, which are not reduced.
- **Hair:** turn on *Preserve Hair Strands* and keep about half.
- **Small accessories:** little to gain; round parts turn into polygons quickly.

#### Cascading avatar UI: targets and reachable counts

In the **Avatar Mesh Simplification - Touma Fork**, each renderer row shows the target you set, exactly as typed. The slider's maximum is the mesh's triangle count after Avatar Optimizer's removals, so it is the same every time. When preserve options or the clipping limits keep the NDMF preview above the target — e.g. you ask for `0` but it can only reach `12345` — the reachable count appears next to the field in orange; **click it** to set the target to that count. The total uses the preview's actual counts, and shows *(preview pending: N)* while some previews are still running.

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
2. Select a GameObject that carries an old component — a **"Migrate to Touma Fork"** button appears at the top of its Inspector; click it. To convert a whole avatar at once, use **Tools ▸ Mesh Simplification - Touma Fork ▸ Migrate old settings (selected hierarchy)** on the avatar root. Each old component is replaced in place by its new equivalent. The tuned values carry over — each renderer's target, its enabled / fixed flags and protected bones, plus the budget and auto adjust; the options start from this fork's defaults (*Preserve Texture Mapping* and *Preserve Shading* on, the rest off), because several old options work against the newer features.
3. When everything looks correct, **uninstall the old package**.

> Migration must run while the old package is still installed — the old components have to be loadable, not shown as "missing script".

**Updating this package from 4.2.7 or earlier** needs no migration. Triangle targets and the features of this fork (*Preserve Texture Mapping*, *Small Parts*, *Hair Strands*) are kept, and *Preserve Shading* is turned on everywhere; older options that work against the current algorithm (*Preserve Border Edges*, *Preserve Surface Curvature* and the other advanced ones) go back to their defaults once. The inspector lists what was turned off, so you can turn on again what you need.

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

這是 [Ram.Type-0 的 Meshia Mesh Simplification](https://github.com/RamType0/Meshia.MeshSimplification) 的 fork。保留原本 Unity Job System + Burst 的高速非同步核心，針對 VRChat 角色重新調整減面演算法，以 **外觀保真** 為目標：貼圖不變形、接縫不裂開、小金屬配件保持圓形、關節彎曲不變形、多層衣物不穿模，Cascading 元件也能準確預估上傳後的面數。

### 這個 fork 新增了什麼

減面演算法是透過「視覺評估迴圈」重新調整的(把原始與減面後的臉、身體、衣服渲染出來比對,包含表情與彎曲姿勢):

- **雙精度誤差計算**:avatar 的 mesh 通常離原點約 1 公尺,原版的單精度誤差在那裡幾乎只剩捨入噪音。光是這點就消除了臉部嘴唇的尖刺與眼睛的破綻。
- **接縫焊接**:因 UV 接縫或硬邊而分裂的頂點會一起移動,接縫不再裂開(低面數時身體不再出現破洞)。
- **只保護真正的邊界**:邊界保護只作用在真正的開口(下襬、袖口、挖空處),並使用邊界平面約束,保持形狀的同時仍可沿邊界減面。
- **考慮彎曲姿勢**:誤差也會在手肘、膝蓋、手腕、手指彎曲,以及 PhysBone 控制的部位(尾巴、緞帶、項鍊等)捲曲的姿勢下計算,彎曲需要的環狀結構會被保留。手與手指(依骨骼保護清單)預設不減面,素體和手套都適用,只有其他部分不足以達到目標面數時才會一起減,這時仍會優先保留指節;戒指、手環等只是戴在手上的飾品則照你設的目標減面。
- **快速的 preview**:拖動滑桿、切換選項或更換材質時只重算受影響的部分,編輯時 NDMF preview 能即時跟上。
- **避免層間穿模**(Cascading 元件):物件與其他層相距幾公釐內的區域,減面造成的偏移會被限制在間隙的一部分內,皮膚或內層衣物不會穿出。同一網格的背面也算(薄緞帶、雙面布料);整片都是雙面的網格(例如髮片)若因此達不到目標,這部分限制會放寬。
- **考慮常駐的 blendshape**(例如調整腿型的體型 blendshape):以實際顯示的形狀判斷要合併哪些頂點。
- **面數與上傳結果一致**(Cascading 元件):Avatar Optimizer 之後會刪除的部分(Remove Mesh In Box / By BlendShape / By Mask)會先移除再減面;會被動畫、開關或 VRCFury 打開的停用物件會列入並計算;位於 VRCFury *Delete During Upload* 底下或標為 EditorOnly 的物件則排除。上傳時會由 Modular Avatar(Merge Armature)或 VRCFury(Armature Link)合併骨架的服裝,preview 也會視為已合併來計算。
- **修正合併後的 blendshape 法線**(原本被當成單位向量正規化)。

#### 選項

| 選項 | 預設 | 用途 |
| --- | --- | --- |
| **Preserve Texture Mapping** | 開 | 避免貼圖、印花、logo 被拉扯(把 UV 納入誤差)。建議一律開啟。 |
| **Preserve Patterns** | 關 | 適合純色布料上的印花、線條與 logo:把較多面數用在主貼圖顏色變化的地方、較少用在純色區域,讓圖案邊界保持平順。圖案邊界變成鋸齒時再開,並搭配 *Preserve Texture Mapping*。滿版細節的 mesh 則差別不大。 |
| **Preserve Border Edges** | 關 | 鎖住下襬、袖口、挖空處等開放邊緣。手與手指由「依骨骼保護清單」保護,與此選項無關;戒指等飾品只有在開啟此選項時才會保留。 |
| **Preserve Small Parts** | 關 | 讓金屬雞眼扣、環、鈕扣、鉚釘等小零件保持圓滑。有小金屬配件的衣服再開;小零件不重要的 mesh(例如臉裡的牙齒)會浪費面數。 |
| **Preserve Shading** | 開 | 一併計算法線偏移,讓金色背帶、飾邊等有光澤或金屬感的部位維持原本的反光。對鞋子、襯衫等表面平滑的 mesh 也有幫助;由大量細小零件組成的 mesh(鍊條、串珠)則差別不大。 |
| **Preserve Hair Strands** | 關 | 頭髮專用。保住髮尾與髮束的線條、不讓看得見的髮束斷掉,並優先減去被其他髮束遮住的部分,頭髮通常可以減到約一半。減面以建置當下 blend shape 顯示的髮型為準;若會在遊戲中切換髮型,請逐一確認。 |
| **Avoid Clipping Between Layers**(Cascading 元件) | 開 | 見上方說明。非常貼身的衣物可能會比目標多留一些面數。 |

較少用到的設定(UV 誤差權重、法線翻轉門檻、表面曲率、重心座標內插、最佳位置限制)收在 **Advanced**。*Smart Link* 與 *Preserve UV Seams* 已停用:實測會撕裂嘴角、浪費面數,而接縫現在由減面器本身焊接。材質邊界一律保留。

#### 效果對照

左:原始 mesh。中、右:減到相同面數的結果。

**Preserve Texture Mapping** — 貼圖不會跑位,皮膚也不會沿著 UV 接縫裂開。

![Preserve Texture Mapping](https://raw.githubusercontent.com/touma-tw/Meshia.MeshSimplification/main/.github/images/preserve-texture-mapping.webp)

**Preserve Small Parts** — 金屬雞眼扣維持圓形。

![Preserve Small Parts](https://raw.githubusercontent.com/touma-tw/Meshia.MeshSimplification/main/.github/images/preserve-small-parts.webp)

**Avoid Clipping Between Layers** — 緊身上衣不會被皮膚穿出來。

![Avoid Clipping Between Layers](https://raw.githubusercontent.com/touma-tw/Meshia.MeshSimplification/main/.github/images/avoid-clipping-between-layers.webp)

**Preserve Shading** — 有光澤或金屬感部位的反光維持原本的位置與形狀(選項關閉/開啟)。

![Preserve Shading](https://raw.githubusercontent.com/touma-tw/Meshia.MeshSimplification/main/.github/images/preserve-shading.webp)

**Preserve Hair Strands** — 彎曲的細髮束保住長度與弧線。

![Preserve Hair Strands](https://raw.githubusercontent.com/touma-tw/Meshia.MeshSimplification/main/.github/images/preserve-hair-strands.webp)

**PhysBone 部位(4.3.0)** — 尾巴會跟著 PhysBone 彎曲,不再變成一片片平面。

![PhysBone 部位(4.3.0)](https://raw.githubusercontent.com/touma-tw/Meshia.MeshSimplification/main/.github/images/physbone-parts.webp)

**緊貼衣物(4.3.0)** — 皮膚不會從緊貼的絲襪穿出來。

![緊貼衣物(4.3.0)](https://raw.githubusercontent.com/touma-tw/Meshia.MeshSimplification/main/.github/images/tight-layers.webp)

**細緻飾品(4.3.0)** — 細小的鏈環不會消失。

![細緻飾品(4.3.0)](https://raw.githubusercontent.com/touma-tw/Meshia.MeshSimplification/main/.github/images/fine-jewelry.webp)

#### 調參指南

- **臉**:多數人臉部不減面。若要減,用預設值保留約一半面數,表情仍能維持。
- **身體**:減超過約 40%(保留不到約 6 成)就會開始看得出來。
- **衣服**:保持 *Preserve Texture Mapping* 開啟。大件衣服通常保留 15–35% 面數仍可接受;馬甲、有雞眼扣的皮帶等有小配件的衣物請開 *Preserve Small Parts*;線條或印花變成鋸齒時請開 *Preserve Patterns*。連手一起的連身衣和手套要把目標設高一些:光是手部就可能有 4,500 個不減面的三角形。
- **頭髮**:開啟 *Preserve Hair Strands*,保留約一半。
- **小配件**:可省的面數少,圓形零件很快就會變成多邊形。

#### Cascading 介面：目標與可達面數

在 **Avatar Mesh Simplification - Touma Fork** 的清單中，每個 renderer 那一列的數字欄位顯示你設定的目標，輸入什麼就是什麼。拉桿上限是扣掉 Avatar Optimizer 刪除部分後的面數，每次都一樣。若保留選項或防穿模限制讓 NDMF preview 降不到目標——例如你設 `0` 但只能到 `12345`——欄位旁會用橘字顯示可達面數，**點一下**就會把目標設成該數字。總數使用 preview 的實際面數，還有 preview 沒算完時會顯示 *(preview pending: N)*。需開啟 NDMF preview。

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
2. 選取掛著舊元件的物件——它的 Inspector 最上方會出現 **「Migrate to Touma Fork」** 按鈕，點下去即可。要一次處理整個 avatar，對 avatar 根物件使用 **Tools ▸ Mesh Simplification - Touma Fork ▸ Migrate old settings (selected hierarchy)**。每個舊元件都會原地換成對應的新元件。會沿用你調過的數值：每個 renderer 的目標面數、啟用與固定設定、保護骨骼，以及總預算與自動分配；選項一律從本 fork 的預設值開始(只開 *Preserve Texture Mapping* 與 *Preserve Shading*)，因為部分舊選項會和新功能互相牴觸。
3. 確認一切正常後，**移除舊套件**。

> 遷移必須在舊套件仍安裝的狀態下進行——舊元件要能載入，不能是「missing script」。

**從本套件 4.2.7 以前的版本更新**不需要遷移。目標面數與本 fork 的功能(*Preserve Texture Mapping*、*Small Parts*、*Hair Strands*)都會保留,*Preserve Shading* 則全部開啟;會影響目前演算法的舊選項(*Preserve Border Edges*、*Preserve Surface Curvature* 與其他進階選項)會回到預設值一次。Inspector 會列出被關閉的選項,需要的話可以重新開啟。

---

## 日本語

これは [Ram.Type-0 氏の Meshia Mesh Simplification](https://github.com/RamType0/Meshia.MeshSimplification) のフォークです。Unity Job System + Burst による高速・非同期処理の本体はそのままに、VRChat アバターの**見た目を保つ**ことに特化して簡略化アルゴリズムを作り直しました。テクスチャが歪まない・継ぎ目が割れない・小さな金具が丸いまま・関節を曲げても崩れない・重ね着が突き抜けない、に加え、Cascading コンポーネントはアップロード後の三角形数を予測します。

オリジナルの功績はすべて Ram.Type-0 氏に帰属します。[オリジナルのリポジトリ](https://github.com/RamType0/Meshia.MeshSimplification)・[ドキュメント](https://ramtype0.github.io/Meshia.MeshSimplification/)もご覧ください。

### このフォークで追加された機能

簡略化アルゴリズムは、元のメッシュと簡略化後のメッシュ(顔・体・衣装、表情や関節を曲げたポーズを含む)をレンダリングして比較する評価ループで作り直しました。

- **倍精度の誤差計算**:アバターのメッシュは原点から約1 mの位置にあり、元の単精度の誤差計算ではほぼ丸め誤差だけになっていました。これだけで顔の唇のトゲや目の破綻が解消されました。
- **継ぎ目の溶接**:UVの継ぎ目やハードエッジで分割された頂点を一緒に動かすため、継ぎ目が割れなくなりました(低ポリでも体に穴が開きません)。
- **本当の縁だけを保護**:縁の保護は裾・袖口・切り欠きなどの本当の開口部にのみ適用され、形を保ったまま縁に沿った簡略化もできる境界平面を使います。
- **曲げたポーズも考慮**:肘・膝・手首・指を曲げたポーズに加え、PhysBone で揺れる部分(尻尾・リボン・ネックレスなど)を曲げたポーズでも誤差を計算するため、曲げるのに必要なリング状の構造が残ります。手と指(ボーン別リスト)は、素体でも手袋でも既定では削減しません(残りの部分だけでは目標に届かない場合を除く。その場合も指の関節を優先して残します)。指輪やブレスレットなど、手に着けているだけのアクセサリーは目標どおりに削減します。
- **高速なプレビュー**:スライダー・オプション・マテリアルの変更時は影響する部分だけを再計算するため、編集中も NDMF プレビューがすぐに追従します。
- **レイヤー間の貫通防止**(Cascadingコンポーネント):他のレイヤーから数ミリ以内の部分では、簡略化による変位を隙間の一部に制限し、肌やインナーが突き抜けないようにします。同じメッシュの裏面も対象です(薄いリボン、両面の布)。全体が両面のメッシュ(髪の毛束など)で目標に届かない場合は、この部分の制限を緩めます。
- **常時オンのブレンドシェイプを考慮**(脚を細くする体型調整など):実際に表示される形状でマージを判断します。
- **アップロード結果と一致する三角形数**(Cascadingコンポーネント):Avatar Optimizer が後で削除する部分(Remove Mesh In Box / By BlendShape / By Mask)は簡略化の前に取り除きます。アニメーション・トグル・VRCFury で有効化される非アクティブなオブジェクトはリストに含めて数え、VRCFury の *Delete During Upload* 配下や EditorOnly のオブジェクトは除外します。アップロード時に Modular Avatar(Merge Armature)や VRCFury(Armature Link)で統合される衣装は、プレビューでも統合済みとして計算します。
- **マージ後のブレンドシェイプ法線を修正**(以前は単位ベクトルのように正規化されていました)。

#### オプション

| オプション | 既定値 | 用途 |
| --- | --- | --- |
| **Preserve Texture Mapping** | オン | テクスチャ・プリント・ロゴの歪みを防ぎます(UVを誤差に含める)。常にオンを推奨。 |
| **Preserve Patterns** | オフ | 無地の布にあるプリント・ライン・ロゴ向け。メインテクスチャの色が変わる部分に三角形を多く、無地の部分には少なく使い、模様の境界をなめらかに保ちます。境界がギザギザになるときに、*Preserve Texture Mapping* と併用してください。全体に細かい柄があるメッシュではあまり差が出ません。 |
| **Preserve Border Edges** | オフ | 裾・袖口・切り欠きなどの開いた縁を固定します。手と指はこの設定に関係なくボーン別リストで保護されます。指輪などのアクセサリーは、この設定がオンのときだけ保持されます。 |
| **Preserve Small Parts** | オフ | 金属のハトメ・リング・ボタン・リベットなど小さなパーツの丸みを保ちます。小さな金具のある衣装で有効にしてください。小さなパーツが重要でないメッシュ(顔の中の歯など)では三角形を無駄にします。 |
| **Preserve Shading** | オン | 法線のずれも計算に含めて、金色のストラップや縁取りなど光沢・金属パーツの反射を保ちます。靴やシャツなど滑らかなメッシュにも有効です。細かいパーツが多いメッシュ(チェーン、ビーズ)ではあまり差が出ません。 |
| **Preserve Hair Strands** | オフ | 髪のメッシュ専用。毛先と毛束のラインを保ち、見えている毛束を途切れさせず、他の毛束に隠れた部分から先に削減するので、髪はたいてい半分ほどまで減らせます。ビルド時にブレンドシェイプで表示されている髪型を基準に削減するため、ゲーム内で髪型を切り替える場合はそれぞれ確認してください。 |
| **Avoid Clipping Between Layers**(Cascadingコンポーネント) | オン | 上記参照。非常にタイトな衣装では、目標より少し多く三角形が残ることがあります。 |

あまり使わない設定(UV誤差の重み、法線反転のしきい値、表面曲率、重心座標補間、最適位置の制限)は **Advanced** にあります。*Smart Link* と *Preserve UV Seams* は廃止しました:テストでは口角を裂き、三角形を無駄にしていました。継ぎ目は簡略化処理自体が溶接します。マテリアル境界は常に保持されます。

#### 効果の比較

左:元のメッシュ。中央・右:同じ三角形数まで削減した結果。

**Preserve Texture Mapping** — テクスチャがずれず、肌が UV の継ぎ目に沿って割れることもありません。

![Preserve Texture Mapping](https://raw.githubusercontent.com/touma-tw/Meshia.MeshSimplification/main/.github/images/preserve-texture-mapping.webp)

**Preserve Small Parts** — 金属のハトメが丸いままです。

![Preserve Small Parts](https://raw.githubusercontent.com/touma-tw/Meshia.MeshSimplification/main/.github/images/preserve-small-parts.webp)

**Avoid Clipping Between Layers** — タイトな服から肌が突き抜けません。

![Avoid Clipping Between Layers](https://raw.githubusercontent.com/touma-tw/Meshia.MeshSimplification/main/.github/images/avoid-clipping-between-layers.webp)

**Preserve Shading** — 光沢・金属パーツの反射の位置と形を保ちます(オプションのオフ/オン)。

![Preserve Shading](https://raw.githubusercontent.com/touma-tw/Meshia.MeshSimplification/main/.github/images/preserve-shading.webp)

**Preserve Hair Strands** — カーブした細い毛束の長さと形を保ちます。

![Preserve Hair Strands](https://raw.githubusercontent.com/touma-tw/Meshia.MeshSimplification/main/.github/images/preserve-hair-strands.webp)

**PhysBone で揺れるパーツ(4.3.0)** — 尻尾が PhysBone に沿って曲がり、平らな板状になりません。

![PhysBone で揺れるパーツ(4.3.0)](https://raw.githubusercontent.com/touma-tw/Meshia.MeshSimplification/main/.github/images/physbone-parts.webp)

**密着した衣装(4.3.0)** — 密着したストッキングから肌が突き抜けません。

![密着した衣装(4.3.0)](https://raw.githubusercontent.com/touma-tw/Meshia.MeshSimplification/main/.github/images/tight-layers.webp)

**細かいアクセサリー(4.3.0)** — チェーンの小さな輪が消えません。

![細かいアクセサリー(4.3.0)](https://raw.githubusercontent.com/touma-tw/Meshia.MeshSimplification/main/.github/images/fine-jewelry.webp)

#### チューニングガイド

- **顔**:多くの人は顔を削減しません。削減する場合も、既定値で約半分を残せば表情は保たれます。
- **体**:約 40% を超えて削減する(約 6 割未満しか残さない)と目立ち始めます。
- **衣装**:*Preserve Texture Mapping* はオンのまま。大きな衣装は 15〜35% 程度まで減らせることが多いです。コルセットやハトメ付きベルトなど金具のある衣装は *Preserve Small Parts* を、ラインやプリントがギザギザになる場合は *Preserve Patterns* をオンに。手まで覆うボディスーツや手袋は目標を高めにしてください。手だけで 4,500 三角形ほどあり、削減されません。
- **髪**:*Preserve Hair Strands* をオンにし、約半分を残してください。
- **小物**:削減できる量が少なく、丸いパーツはすぐ多角形になります。

#### Cascading UI：目標値と到達可能な数

**Avatar Mesh Simplification - Touma Fork** のリストでは、各 renderer の行の数値フィールドに入力した目標値がそのまま表示されます。スライダーの最大値は Avatar Optimizer による削除後の三角形数で、毎回同じ値になります。保持オプションや貫通防止の制限により NDMF プレビューが目標まで下がらない場合——たとえば `0` を指定しても `12345` までしか下がらない場合——到達可能な数がフィールドの横にオレンジ色で表示され、**クリックすると**その数が目標に設定されます。合計はプレビューの実際の数を使い、計算中のプレビューがある間は *(preview pending: N)* と表示されます。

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
2. 旧コンポーネントが付いた GameObject を選択すると、Inspector の上部に **「Migrate to Touma Fork」** ボタンが表示されるのでクリックします。アバター全体を一度に変換するには、アバターのルートで **Tools ▸ Mesh Simplification - Touma Fork ▸ Migrate old settings (selected hierarchy)** を使います。各旧コンポーネントはその場で新コンポーネントに置き換えられます。調整した値——各 renderer の目標三角形数、有効／固定の設定、保護ボーン、全体の予算と自動調整——は引き継がれ、オプションは本フォークの既定値(*Preserve Texture Mapping* と *Preserve Shading* のみオン)になります。旧オプションの一部は新しい機能と相性が悪いためです。
3. すべて問題なければ、**旧パッケージをアンインストール**します。

> 移行は旧パッケージがインストールされている間に行う必要があります（旧コンポーネントが「missing script」ではなく読み込める状態であること）。

**本パッケージの 4.2.7 以前からの更新**に移行作業は不要です。目標三角形数と本フォークの機能(*Preserve Texture Mapping*・*Small Parts*・*Hair Strands*)は保持され、*Preserve Shading* はすべてオンになり、現在のアルゴリズムと相性の悪い古いオプション(*Preserve Border Edges*・*Preserve Surface Curvature* とその他の詳細設定)は一度だけ既定値に戻ります。オフになったオプションはインスペクターに表示されるので、必要なものはオンにし直してください。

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

## Changelog

### 4.3.2

**English**

- New option *Preserve Patterns* (off by default) for prints, stripes and logos on plain fabric. More triangles go where the main texture changes its color, and fewer into plain areas, where a shifted texture is not seen. On a bodysuit reduced from 11,914 to 9,000 triangles, the area showing the wrong color fell from 0.33% to 0.04%. The rest of the shape gives up a little in return, and on meshes covered in detail it makes little difference, so turn it on only where borders get jagged.
- Fixed a vertex and the triangles around it breaking on some meshes that contain triangles without any area. On one pair of pants, 50 triangles were damaged at certain targets.
- Fixed gaps that showed the dark inside of a strand, mostly once hair moved, with *Preserve Hair Strands* on. The two sides of a flat strand are now kept from passing through each other, at rest and when it swings. At very low targets small gaps can remain.
- Hair attached with MA Bone Proxy was torn off the head in the poses the preview measures, so the preview could differ from the upload. Both now give the same result.
- With *Preserve Patterns* off, only three kinds of meshes change: those with such triangles, hair with *Preserve Hair Strands* on, and, in the preview, meshes attached with MA Bone Proxy.

**繁體中文**

- 新增選項 *Preserve Patterns*(預設關閉),適合純色布料上的印花、線條與 logo。主貼圖有顏色變化的地方會分到較多面數,貼圖偏移也看不出來的純色區域則較少。以一件從 11,914 減到 9,000 面的連身衣為例,顏色跑錯的面積從 0.33% 降到 0.04%。相對地,其他部位的形狀誤差會稍微增加;滿版細節的 mesh 則差別不大,所以只在圖案邊界變成鋸齒時開啟即可。
- 修正部分 mesh 含有面積為零的三角形時,某個頂點和周圍的三角形會壞掉的問題。以一條長褲為例,在某些目標面數下會有 50 個三角形損壞。
- 修正開啟 *Preserve Hair Strands* 時,頭髮(尤其是擺動時)出現破洞、露出深色內側的問題。現在不論靜止或擺動,都會避免扁平髮束的前後兩面互相穿過。目標面數很低時,仍可能留下小縫。
- 用 MA Bone Proxy 掛到頭上的頭髮,在預覽測量的姿勢裡會和頭分開,使預覽可能和上傳結果不同。現在兩邊的結果一致。
- *Preserve Patterns* 關閉時,只有三種 mesh 的結果會改變:含這類三角形的、開啟 *Preserve Hair Strands* 的頭髮,以及預覽中用 MA Bone Proxy 掛上的 mesh。

**日本語**

- 新しいオプション *Preserve Patterns* を追加しました(既定はオフ)。無地の布にあるプリント・ライン・ロゴ向けです。メインテクスチャの色が変わる部分に三角形を多く使い、テクスチャがずれても見えない無地の部分から先に削減します。11,914 から 9,000 三角形に減らしたボディスーツでは、違う色が見える面積が 0.33% から 0.04% になりました。その分、他の部分の形状の誤差は少し増えます。全体に細かい柄があるメッシュではあまり差が出ないため、模様の境界がギザギザになるときだけオンにしてください。
- 面積がゼロの三角形を含む一部のメッシュで、頂点とその周りの三角形が壊れる問題を修正しました。あるパンツでは、特定の目標三角形数で 50 個の三角形が壊れていました。
- *Preserve Hair Strands* がオンのとき、主に髪が揺れると穴が開いて暗い内側が見える問題を修正しました。静止時も揺れたときも、平たい毛束の表と裏が互いを突き抜けないようにしています。目標の三角形数がかなり少ない場合は、小さな隙間が残ることがあります。
- MA Bone Proxy で頭に付けた髪が、プレビューの計測用ポーズでは頭から離れてしまい、プレビューとアップロードの結果が異なることがありました。どちらも同じ結果になります。
- *Preserve Patterns* がオフの場合、結果が変わるのは、こうした三角形を含むメッシュ、*Preserve Hair Strands* がオンの髪、そしてプレビューでは MA Bone Proxy で付けたメッシュだけです。

### 4.3.1

**English**

- Fixed knuckles collapsing after upload, although the preview was fine, on avatars where another tool rebuilds the humanoid rig during the build (for example ASCEND ScaleEditor). Hands and fingers lost their protection there, and elbows, knees and fingers were no longer measured while bent. If you use such a tool, upload your avatar again.
- Fixed fingers losing their knuckles on gloves and bodies whose target is too low to keep the hands untouched (since 4.2.8). Hands are still reduced in that case, but now take priority over the rest. On a glove reduced to 3,500 triangles, the error of the hand in a fist fell from 1.5 mm to 0.5 mm; the sleeve gives up a little more instead.
- To keep fingers completely untouched, raise the target of that mesh. Other meshes keep their results.

**繁體中文**

- 修正部分 avatar 在 preview 正常、上傳後指節卻塌陷的問題。如果有其他工具在建置時重建 humanoid 骨架(例如 ASCEND ScaleEditor),手與手指會失去保護,手肘、膝蓋、手指彎曲時的誤差也不再計算。如果你有使用這類工具,請重新上傳 avatar。
- 修正手套或素體的目標面數低到無法完整保留手部時,指節消失的問題(4.2.8 起)。這種情況下手部仍會減面,但會優先於其他部位保留。以減到 3,500 面的手套為例,握拳時手部的誤差從 1.5 mm 降到 0.5 mm;相對地,袖子的誤差會稍微增加。
- 想讓手指完全不減面,請提高該 mesh 的目標面數。其他 mesh 的減面結果不變。

**日本語**

- プレビューでは正常なのに、アップロード後に指の関節がつぶれることがある問題を修正しました。ビルド中に別のツール(ASCEND ScaleEditor など)が Humanoid リグを作り直すアバターでは、手と指の保護が効かず、肘・膝・指を曲げたポーズの誤差も計算されていませんでした。このようなツールをお使いの場合は、アバターを再アップロードしてください。
- 手を完全に保護すると届かないほど目標が低い手袋や素体で、指の関節がなくなる問題を修正しました(4.2.8 以降)。この場合も手は削減されますが、他の部分より優先して残します。3,500 三角形に減らした手袋では、握りこぶしにしたときの手の誤差が 1.5 mm から 0.5 mm になりました。その分、袖の誤差は少し増えます。
- 指をまったく削減したくない場合は、そのメッシュの目標三角形数を上げてください。その他のメッシュの削減結果は変わりません。

### 4.3.0

**English**

- Fixed tails, necklaces and other parts moved by PhysBones turning into flat sheets once they swing. A part that is straight at rest lost the vertices it needs to bend; simplification now also measures these parts while bent (VRChat PhysBones and Dynamic Bone). If you uploaded an avatar with such a part, upload it again.
- Fixed faceted gems and other hard-edged small parts that could hardly be reduced and used up the triangles of the rest. On a tail with 18 gems of a few millimeters, the gems kept 31% of all triangles.
- Fixed skin coming through tight stockings and similar layers: folds between vertices, the sum of several merges and gaps below 0.1 mm slipped past the check. Under tight layers, low triangle targets also give better results than before.
- Fixed small parts vanishing entirely when the limits against clipping held most of a mesh.
- Results change for meshes with such parts, mostly for the better at the same triangle count. Check your avatar once after updating.

**繁體中文**

- 修正尾巴、項鍊等由 PhysBone 控制的部位,擺動時變成一片平面的問題。靜止時筆直的部位會失去彎曲所需的頂點;現在減面時也會計算這些部位彎曲時的誤差(支援 VRChat PhysBone 與 Dynamic Bone)。如果已上傳的 avatar 有這類部位,請重新上傳。
- 修正切割寶石等硬邊小零件幾乎無法減面、佔用其他部位面數的問題。以一條有 18 顆數毫米寶石的尾巴為例,這些寶石原本就用掉 31% 的面數。
- 修正皮膚從絲襪等緊貼的衣物穿出的問題:頂點之間的摺痕、多次合併的累積偏移,以及小於 0.1 mm 的間距,原本都會漏過檢查。在緊貼的衣物底下,較低的目標面數效果也比以前好。
- 修正防穿模限制鎖住大部分 mesh 時,小零件整個消失的問題。
- 有這類零件的 mesh 減面結果會改變,多數在相同面數下更好。更新後請檢查一次你的 avatar。

**日本語**

- 尻尾やネックレスなど PhysBone で揺れるパーツが、動くと平らな板のようになる問題を修正しました。静止時にまっすぐなパーツは、曲げるのに必要な頂点を失っていました。これらのパーツを曲げた状態でも誤差を計算するようにしました(VRChat PhysBone と Dynamic Bone に対応)。該当するパーツのあるアバターをアップロード済みの場合は、再アップロードしてください。
- カットされた宝石など、角の立った小さなパーツがほとんど削減できず、他の部分の三角形を使い切っていた問題を修正しました。数ミリの宝石が 18 個付いた尻尾では、宝石だけで全体の 31% を使っていました。
- ストッキングなど密着した衣装から肌が突き抜ける問題を修正しました。頂点と頂点の間の折れ目、複数回の削減によるずれの累積、0.1 mm 未満の隙間がチェックをすり抜けていました。密着した衣装の下では、低い目標三角形数でも以前よりきれいになります。
- 突き抜け防止の制限がメッシュの大部分にかかると、小さなパーツが丸ごと消えることがある問題を修正しました。
- こうしたパーツのあるメッシュは削減結果が変わります(多くは同じ三角形数でより良くなります)。更新後にアバターを一度確認してください。

### 4.2.8

**English**

- *Preserve Shading* works much better and is now on by default. On a gold swimsuit reduced from 3,440 to 2,000 triangles, the surface normals behind its reflections turn by 2.1° on average instead of 5.0°. It is also turned on in existing setups when you update.
- Updating resets old options once: *Preserve Border Edges*, *Preserve Surface Curvature* and the other advanced options go back to off, because they work against the current algorithm. Triangle targets, *Preserve Texture Mapping*, *Small Parts* and *Hair Strands* are kept, and the inspector lists what was turned off.
- Fixed round beads collapsing into spikes or boxes: the ends of UV seams were mistaken for open edges.
- Fixed gloves losing part of the sleeve when the target was too low to keep the hands untouched. Hands are now reduced too in that case, and the target is reached.
- Results change slightly for most meshes. Check your avatar once after updating.

**繁體中文**

- *Preserve Shading* 效果大幅改善,並改為預設開啟。一件金色泳裝從 3,440 面減到 2,000 面時,影響反光的表面法線平均只偏移 2.1°,關閉時為 5.0°。更新後,既有設定也會自動開啟。
- 更新時會重置一次舊選項:*Preserve Border Edges*、*Preserve Surface Curvature* 與其他進階選項會影響目前的演算法,因此改回關閉。目標面數、*Preserve Texture Mapping*、*Small Parts* 與 *Hair Strands* 都會保留,Inspector 會列出被關閉的選項。
- 修正圓珠減面後變成尖刺或方塊的問題:原本會把 UV 接縫的末端誤判為開放邊緣。
- 修正手套的目標面數低到無法完整保留手部時,袖子缺一塊的問題。這種情況下手部會一起減面,也能確實達到目標面數。
- 大多數 mesh 的減面結果會有些微變化,更新後請檢查一次你的 avatar。

**日本語**

- *Preserve Shading* の効果を大幅に改善し、既定でオンにしました。金色の水着を 3,440 から 2,000 三角形に減らした場合、反射を左右する法線のずれは平均 2.1° です(オフでは 5.0°)。更新すると、既存の設定でも自動的にオンになります。
- 更新時に古いオプションを一度だけリセットします。*Preserve Border Edges*・*Preserve Surface Curvature* とその他の詳細設定は、現在のアルゴリズムと相性が悪いためオフに戻ります。目標三角形数と *Preserve Texture Mapping*・*Small Parts*・*Hair Strands* は保持され、オフになったオプションはインスペクターに表示されます。
- 丸いビーズがとげや箱のような形になる問題を修正しました。UV シームの端を開いた縁と誤認していました。
- 手を完全に保護すると届かないほど目標が低い手袋で、袖の一部が欠ける問題を修正しました。この場合は手も削減し、目標に到達します。
- ほとんどのメッシュで削減結果がわずかに変わります。更新後にアバターを一度確認してください。

### 4.2.7

**English**

- New option *Preserve Hair Strands* (off by default, for hair meshes only): keeps strand tips and the curve of thin strands, never breaks a visible strand unless the target cannot be reached otherwise, and reduces strands hidden under others first. At half the triangles of a test hair (17,391 → 8,700), 67 of 239 visible tips used to get more than 1 mm shorter; with the option none do.
- With the option on, hair is simplified in the shape its blend shapes display at build time. If you switch hairstyles in game, check each of them.
- Results of meshes without the option are unchanged.

**繁體中文**

- 新增 *Preserve Hair Strands* 選項(預設關閉,頭髮專用):保住髮尾與細髮束的弧線,除非達不到目標面數,否則看得見的髮束不會斷掉,並優先減去被其他髮束遮住的部分。測試用的頭髮減到一半(17,391 → 8,700 面)時,以往 239 個看得見的髮尾中有 67 個會縮短超過 1 mm,開啟後為 0 個。
- 開啟後,減面以建置當下 blend shape 顯示的髮型為準。若會在遊戲中切換髮型,請逐一確認。
- 沒有開啟這個選項的 mesh,減面結果不變。

**日本語**

- 新オプション *Preserve Hair Strands* を追加(既定はオフ、髪のメッシュ専用):毛先と細い毛束のカーブを保ち、目標に届かない場合を除いて見えている毛束を途切れさせず、他の毛束に隠れた部分から先に削減します。テスト用の髪を半分(17,391 → 8,700 三角形)にしたとき、これまでは見えている毛先 239 本のうち 67 本が 1 mm を超えて短くなっていましたが、オンにすると 0 本になりました。
- オンの場合、ビルド時にブレンドシェイプで表示されている髪型を基準に削減します。ゲーム内で髪型を切り替える場合は、それぞれ確認してください。
- このオプションを使わないメッシュの削減結果は変わりません。

### 4.2.5

**English**

- Fixed the preview and the build hanging on meshes that hide a part by collapsing it into one point (for example hair opened by a blend shape). In a synthetic test, 1,440 vertices in one point took 14.9 s and now take 1 ms. Results for other meshes are unchanged.
- Note: while its blend shape is at 0, such a part looks free to remove, so it is reduced before the rest of its mesh. To keep it, set the target to the mesh's full triangle count or put the part on its own renderer.

**繁體中文**

- 修正 mesh 中有部位被收合到同一點(例如用 blend shape 展開的頭髮)時,preview 與建置會卡住的問題。在模擬測試中,1,440 個頂點收在同一點原本要 14.9 秒,現在是 1 毫秒。其他 mesh 的減面結果不變。
- 注意:blend shape 為 0 時,這類部位看起來刪掉也沒有損失,所以會比同一個 mesh 的其他部分先被減面。想保留的話,請把目標設為該 mesh 的總面數,或把該部位獨立成另一個 renderer。

**日本語**

- 一部のパーツを 1 点に縮めて隠しているメッシュ(ブレンドシェイプで展開する髪など)で、プレビューとビルドが固まる問題を修正しました。模擬データのテストでは、1 点に集まった 1,440 頂点の処理が 14.9 秒から 1 ミリ秒になりました。その他のメッシュの削減結果は変わりません。
- 注意:ブレンドシェイプが 0 の間、このようなパーツは削除しても影響がないと判断されるため、同じメッシュの他の部分より先に削減されます。保持したい場合は、目標をそのメッシュの全三角形数に設定するか、パーツを別のレンダラーに分けてください。

### 4.2.4

**English**

- The NDMF preview is much faster: turning it on for a test avatar with 34 meshes went from 39.5 s of frozen editor to 0.4 s, a slider step from about 1 s to under 0.1 s (Ryzen 7 9800X3D). Simplified meshes are unchanged by this.
- The predicted triangle count matches the upload again for outfits merged by Modular Avatar or VRCFury (the preview reduced rings and gloves that the upload kept).
- Rings, bracelets and other accessories on the hands are now reduced to their target at upload. Turn on *Preserve Border Edges* for a mesh to keep them. Bodies and gloves keep their hands and fingers as before.
- Removing or reordering entries no longer recomputes the others or logs errors.

**繁體中文**

- NDMF preview 大幅加速:在有 34 個 mesh 的測試角色上,開啟 preview 時編輯器卡住的時間從 39.5 秒降到 0.4 秒,拖動滑桿每一步從約 1 秒降到 0.1 秒以下(Ryzen 7 9800X3D)。減面結果不因此改變。
- 修正由 Modular Avatar 或 VRCFury 合併骨架的服裝,預估面數與上傳結果不一致的問題(上傳時保留的戒指和手套,在 preview 中被減面)。
- 戒指、手環等手部飾品,上傳時也會照目標減面。想保留的 mesh 請開啟 *Preserve Border Edges*。素體與手套的手和手指維持原本的保護。
- 移除或重新排列項目時,不再重算其他項目,也不再出現錯誤訊息。

**日本語**

- NDMF プレビューを大幅に高速化:34 メッシュのテスト用アバターで、プレビューを有効にしたときにエディターが固まる時間が 39.5 秒から 0.4 秒に、スライダー操作 1 回あたりが約 1 秒から 0.1 秒未満になりました(Ryzen 7 9800X3D)。この変更による削減結果の違いはありません。
- Modular Avatar や VRCFury でアーマチュアを統合する衣装で、予測した三角形数がアップロード結果と一致しない問題を修正しました(アップロード時に保持される指輪や手袋が、プレビューでは削減されていました)。
- 指輪・ブレスレットなど手に着けるアクセサリーは、アップロード時も目標どおりに削減されます。保持したいメッシュでは *Preserve Border Edges* をオンにしてください。素体と手袋の手・指はこれまでどおり保護されます。
- 項目の削除や並べ替えで、他の項目が再計算されたりエラーが出たりしなくなりました。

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

MIT License. Copyright (c) 2025 Ram.Type-0 (original author); Copyright (c) 2026 touma-tw (fork modifications). See [LICENSE.md](LICENSE.md).

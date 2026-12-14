<template>
  <div class="flow-chart" data-flow-chart>
    <div v-if="zoomable && placed.nodes.length" class="zoom-bar">
      <button type="button" data-zoom="in" @click="zoomBy(0.2)">放大</button>
      <button type="button" data-zoom="out" @click="zoomBy(-0.2)">缩小</button>
      <button type="button" data-zoom="reset" @click="resetZoom">还原</button>
      <span class="zoom-label">{{ zoomText }}</span>
      <span v-if="draggable" class="zoom-label">可拖拽节点调整位置，位置随草稿保存</span>
    </div>
    <div
      v-if="placed.nodes.length"
      ref="canvasRef"
      class="canvas"
      :class="{ pannable: zoomable, dragging: !!dragInfo }"
      :style="zoomable ? { maxHeight: canvasMaxHeight || '480px' } : undefined"
      @pointerdown="onPanDown"
      @pointermove="onPanMove"
      @pointerup="onPanUp"
      @pointercancel="onPanUp"    >
      <svg
        :viewBox="`0 0 ${placed.width} ${placed.height}`"
        :width="placed.width * scale"
        :height="placed.height * scale"
        role="img"
        aria-label="流程图"
      >
        <defs>
          <marker :id="markerId" markerWidth="8" markerHeight="8" refX="7" refY="4" orient="auto">
            <path d="M0,0 L8,4 L0,8 Z" fill="#9aa0a6" />
          </marker>
        </defs>
        <g v-for="edge in placed.edges" :key="edge.key">
          <path :d="edge.d" class="edge-hit" fill="none" stroke="transparent" stroke-width="12" @click.stop="emit('selectEdge', edge.key)" />
          <path :d="edge.d" fill="none" stroke="#c5c8ce" stroke-width="1.5" :marker-end="`url(#${markerId})`" :class="{ 'edge-selected': edge.key === selectedEdge }" />
          <g v-if="edge.label">
            <rect
              :x="edge.lx - labelWidth(edge.label) / 2"
              :y="edge.ly - 11"
              :width="labelWidth(edge.label)"
              height="16"
              rx="3"
              fill="#fff"
            />
            <text :x="edge.lx" :y="edge.ly" text-anchor="middle" class="edge-label">{{ edge.label }}</text>
          </g>
        </g>
        <g
          v-for="node in placed.nodes"
          :key="node.key"
          class="node"
          :class="{ draggable }"
          :data-node-key="node.key"
          :data-node-type="node.type"
          :data-node-state="node.state"
          @pointerdown="onNodeDown(node, $event)"
          @click="onSelect(node.key)"
        >
          <title>{{ node.name }}</title>
          <rect
            :x="node.x"
            :y="node.y"
            :width="boxW"
            :height="boxH"
            :rx="pill(node.type) ? 26 : 8"
            :class="['box', 'clickable', `type-${node.type}`, node.state, { selected: node.key === selected }]"
          />
          <text :x="node.x + boxW / 2" :y="node.y + 20" text-anchor="middle" :class="['type', node.state]">{{ typeLabel(node.type) }}</text>
          <text :x="node.x + boxW / 2" :y="node.y + 38" text-anchor="middle" :class="['name', node.state]">{{ shortName(node.name) }}</text>
          <!-- 快捷创建：悬停节点右侧出现 +。用 pointerdown 直接触发——设计器里节点按下会
               把 pointer capture 指到画布，合成 click 落在画布上，@click 在这里收不到 -->
          <g
            v-if="draggable"
            class="quick-add"
            :data-quick-add="node.key"
            @pointerdown.stop.prevent="emit('quickAdd', node.key)"
            @click.stop
          >
            <circle :cx="node.x + boxW + 14" :cy="node.y + boxH / 2" r="10" />
            <text :x="node.x + boxW + 14" :y="node.y + boxH / 2 + 4" text-anchor="middle" class="quick-add-sign">+</text>
          </g>
        </g>
      </svg>
    </div>
    <p v-else class="empty">没有可绘制的节点</p>
    <div v-if="legend" class="legend">
      <span class="swatch current">当前</span>
      <span class="swatch done">已完成</span>
      <span class="swatch wait">未到</span>
      <span class="swatch rejected">已驳回</span>
    </div>
    <!-- 节点使用说明：折叠面板，默认收起不占画布空间 -->
    <t-collapse v-if="guide" class="guide">
      <t-collapse-panel value="guide" header="节点说明">
        <div v-for="item in guideItems" :key="item.type" class="guide-row">
          <t-tag size="small" variant="light" :class="`guide-tag-${item.type}`">{{ item.title }}</t-tag>
          <span class="guide-text">{{ item.text }}</span>
        </div>
        <p v-if="draggable" class="guide-tip">悬停节点右侧的 + 可快捷创建后继节点；按住节点可拖拽调整位置（随草稿保存）。</p>
      </t-collapse-panel>
    </t-collapse>
  </div>
</template>

<script setup lang="ts">
import { computed, ref, useId } from 'vue';
import { BOX_H, BOX_W, layoutGraph, NODE_GUIDE, shortName, typeLabel, type ChartEdge, type ChartNode, type NodeLayout, type NodeMark } from './flowChart';

const props = defineProps<{
  nodes: ChartNode[];
  edges: ChartEdge[];
  states?: Record<string, NodeMark>;
  selected?: string;
  selectedEdge?: string;
  legend?: boolean;
  zoomable?: boolean;
  canvasMaxHeight?: string;
  /** 设计器打开拖拽：节点可按住拖动，松手发 nodeMove 事件。查看页不开。 */
  draggable?: boolean;
  /** 手动坐标表（definition 的 layout 段）。 */
  layout?: NodeLayout;
  /** 显示节点使用说明折叠面板。 */
  guide?: boolean;
}>();

const emit = defineEmits<{
  select: [key: string];
  selectEdge: [key: string];
  /** 拖拽结束（松手）时上报新坐标。 */
  nodeMove: [key: string, x: number, y: number];
  /** 快捷创建后继节点：入参为源节点键（画布上的 + 按钮）。 */
  quickAdd: [key: string];
}>();

const boxW = BOX_W;
const boxH = BOX_H;
const markerId = `flow-arrow-${useId().replace(/[^a-zA-Z0-9_-]/g, '')}`;
const placed = computed(() => layoutGraph(props.nodes || [], props.edges || [], props.states, props.layout));
/** 只列出当前图里实际出现的节点类型，避免六类说明全铺开。 */
const guideItems = computed(() => {
  const present = new Set((props.nodes || []).map((node) => node.type));
  return NODE_GUIDE.filter((item) => present.has(item.type));
});
const scale = ref(1);
const zoomText = computed(() => `${Math.round(scale.value * 100)}%`);
const canvasRef = ref<HTMLElement | null>(null);
let panning = false;
/** 拖拽中的节点与起点。SVG 坐标 = (鼠标 - 画布左上角) / scale。 */
const dragInfo = ref<{ key: string; startX: number; startY: number; originX: number; originY: number; moved: boolean } | null>(null);

function zoomBy(delta: number) {
  scale.value = Math.min(2.5, Math.max(0.4, Math.round((scale.value + delta) * 10) / 10));
}
function resetZoom() {
  scale.value = 1;
}
/** SVG 内容坐标系下的鼠标位置（扣除缩放）。 */
function svgPoint(event: PointerEvent) {
  const rect = canvasRef.value?.getBoundingClientRect();
  if (!rect) return { x: 0, y: 0 };
  return { x: (event.clientX - rect.left + (canvasRef.value?.scrollLeft || 0)) / scale.value, y: (event.clientY - rect.top + (canvasRef.value?.scrollTop || 0)) / scale.value };
}
function onNodeDown(node: { key: string; x: number; y: number }, event: PointerEvent) {
  if (!props.draggable || event.button !== 0) return;
  const point = svgPoint(event);
  dragInfo.value = { key: node.key, startX: point.x, startY: point.y, originX: node.x, originY: node.y, moved: false };
  // capture 在画布上：节点移动时鼠标出了节点矩形也能继续收事件。
  // 副作用：capture 期间 pointerup 目标被重定向到画布，合成 click 不再落在节点上，
  // 因此节点选中改由 onPanUp 按「未拖动 = 点击」判定，不依赖 @click。
  (canvasRef.value as HTMLElement | null)?.setPointerCapture?.(event.pointerId);
}
function onPanDown(event: PointerEvent) {
  if (!props.zoomable) return;
  const target = event.target as Element | null;
  if (target?.closest('.node, .edge-hit')) return;
  panning = true;
  (event.currentTarget as HTMLElement).setPointerCapture(event.pointerId);
}
function onPanMove(event: PointerEvent) {
  // 拖节点优先：坐标随拖动持续上报（pointer capture 不会触发画布平移）
  if (dragInfo.value) {
    onDragUpdate(event);
    return;
  }
  if (!panning || !canvasRef.value) return;
  canvasRef.value.scrollLeft -= event.movementX;
  canvasRef.value.scrollTop -= event.movementY;
}
function onPanUp(event: PointerEvent) {
  if (dragInfo.value) {
    // 松手时 dragInfo 还在 = 这次按下没被判定成拖动 → 按「点击选中」处理
    // （capture 重定向后合成 click 不可靠，选中必须在这里做）
    const clicked = dragInfo.value;
    dragInfo.value = null;
    if (!clicked.moved) emit('select', clicked.key);
    event.stopPropagation();
    return;
  }
  panning = false;
}
/** 拖拽期间持续上报位置（父组件直接改 layout，图即时刷新）。moved 标记用于松手时区分点击与拖动。 */
function onDragUpdate(event: PointerEvent) {
  const drag = dragInfo.value;
  if (!drag) return;
  const point = svgPoint(event);
  if (Math.abs(point.x - drag.startX) > 2 || Math.abs(point.y - drag.startY) > 2) drag.moved = true;
  emit('nodeMove', drag.key, Math.max(0, Math.round(drag.originX + (point.x - drag.startX))), Math.max(0, Math.round(drag.originY + (point.y - drag.startY))));
}

function pill(type: string) {
  return type === 'start' || type === 'end';
}
function labelWidth(label: string) {
  return Math.max(28, label.length * 12 + 10);
}
function onSelect(key: string) {
  // 查看页（无 draggable）走原生 click；设计器的选中已由 onPanUp 判定，这里不会再触发
  emit('select', key);
}
</script>

<style scoped>
.flow-chart { margin: 8px 0 4px; }
.zoom-bar { display: flex; align-items: center; gap: 8px; margin-bottom: 8px; }
.zoom-bar button { border: 1px solid var(--td-component-border); background: #fff; border-radius: 4px; padding: 2px 8px; cursor: pointer; }
.zoom-label { color: var(--td-text-color-secondary); font-size: 12px; }
.canvas { overflow: auto; padding-bottom: 4px; }
.canvas.pannable { cursor: grab; touch-action: none; }
.canvas.dragging { cursor: grabbing; }
.node.draggable { cursor: move; }
.quick-add { opacity: 0; transition: opacity 0.15s; cursor: pointer; }
.node:hover .quick-add { opacity: 1; }
.quick-add circle { fill: #0052d9; }
.quick-add:hover circle { fill: #0034b5; }
.quick-add-sign { fill: #fff; font-size: 14px; font-weight: 700; pointer-events: none; }
.edge-hit { cursor: pointer; }
.edge-selected { stroke: #0052d9; stroke-width: 2.5; }
.empty { margin: 8px 0; color: var(--td-text-color-secondary); }
.edge-label { font-size: 11px; fill: #5e6670; }
.type { font-size: 11px; fill: #5e6670; }
.name { font-size: 13px; fill: #1f2329; font-weight: 600; }
.type.current, .name.current { fill: #fff; }
.box { stroke-width: 1.5; }
.box.clickable { cursor: pointer; }
.box.type-start { fill: #e8f8f2; stroke: #2ba471; }
.box.type-approve { fill: #f2f3ff; stroke: #0052d9; }
.box.type-cc { fill: #f6f0ff; stroke: #7b61ff; }
.box.type-exclusive { fill: #fff1e9; stroke: #e37318; }
.box.type-parallel { fill: #e8f7ff; stroke: #0594fa; }
.box.type-end { fill: #f3f3f3; stroke: #8b8b8b; }
.box.done { fill: #e8f8f2; stroke: #2ba471; }
.box.current { fill: #0052d9; stroke: #0034b5; }
.box.wait { fill: #fafafa; stroke: #dcdcdc; }
.box.rejected { fill: #fff0ed; stroke: #d54941; }
.box.selected { stroke: #0034b5; stroke-width: 3; }
.legend { display: flex; gap: 12px; margin-top: 8px; color: var(--td-text-color-secondary); font-size: 12px; }
.swatch::before { content: ''; display: inline-block; width: 10px; height: 10px; margin-right: 4px; border-radius: 2px; vertical-align: -1px; }
.swatch.current::before { background: #0052d9; }
.swatch.done::before { background: #2ba471; }
.swatch.wait::before { background: #dcdcdc; }
.swatch.rejected::before { background: #d54941; }
.guide { margin-top: 12px; }
.guide-row { display: flex; align-items: flex-start; gap: 8px; padding: 2px 0; }
.guide-text { color: var(--td-text-color-secondary); font-size: 12px; line-height: 20px; flex: 1; }
.guide-tip { margin: 8px 0 0; color: var(--td-text-color-placeholder); font-size: 12px; }
</style>

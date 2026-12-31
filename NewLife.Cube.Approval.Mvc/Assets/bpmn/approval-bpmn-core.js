/*
 * Approval BPMN <-> FlowGraph 转换核心（无 DOM 依赖，浏览器与 Node 均可运行）。
 * - toBpmnXml(graph)：FlowGraph JSON → BPMN 2.0 XML（供 bpmn-js Modeler 导入）
 * - fromElements(items)：bpmn-js elementRegistry 适配项 → FlowGraph JSON
 * 约定：节点/连线键默认作为 BPMN id；键被清洗（非法字符/重名）时原键存 approval:key。
 * 业务属性全部放在 approval:* 扩展属性上，连线默认为网关原生 default 引用。
 */
(function (root, factory) {
    if (typeof module === 'object' && module.exports) module.exports = factory();
    else root.ApprovalBpmnCore = factory();
})(typeof self !== 'undefined' ? self : this, function () {
    'use strict';

    var NODE_SIZES = {
        start: { w: 36, h: 36 },
        end: { w: 36, h: 36 },
        approve: { w: 100, h: 80 },
        cc: { w: 100, h: 80 },
        exclusive: { w: 50, h: 50 },
        parallel: { w: 50, h: 50 }
    };

    var BPMN_TO_FLOW = {
        'bpmn:StartEvent': 'start',
        'bpmn:UserTask': 'approve',
        'bpmn:SendTask': 'cc',
        'bpmn:ExclusiveGateway': 'exclusive',
        'bpmn:ParallelGateway': 'parallel',
        'bpmn:EndEvent': 'end'
    };

    var FLOW_TAGS = {
        start: 'bpmn:startEvent',
        approve: 'bpmn:userTask',
        cc: 'bpmn:sendTask',
        exclusive: 'bpmn:exclusiveGateway',
        parallel: 'bpmn:parallelGateway',
        end: 'bpmn:endEvent'
    };

    var OP_SYMBOL = { eq: '=', ne: '≠', gt: '>', ge: '≥', gte: '≥', lt: '<', le: '≤', lte: '≤', in: '∈' };

    function escapeXml(value) {
        return String(value == null ? '' : value)
            .replace(/&/g, '&amp;')
            .replace(/</g, '&lt;')
            .replace(/>/g, '&gt;')
            .replace(/"/g, '&quot;');
    }

    function toInt(value, fallback) {
        var n = Number(value);
        return isFinite(n) ? Math.round(n) : fallback;
    }

    function toIntList(list) {
        if (!Array.isArray(list)) return [];
        var out = [];
        list.forEach(function (item) {
            var n = Number(item);
            if (isFinite(n) && n > 0 && out.indexOf(n) < 0) out.push(Math.round(n));
        });
        return out;
    }

    function normalizeAssignee(assignee) {
        var src = assignee && typeof assignee === 'object' ? assignee : {};
        var out = { type: String(src.type == null ? '' : src.type) };
        if (out.type) {
            out.userIds = toIntList(src.userIds);
            out.roleIds = toIntList(src.roleIds);
            out.level = toInt(src.level, 1);
            if (out.level < 1) out.level = 1;
            out.departmentId = toInt(src.departmentId, 0);
            if (out.departmentId < 0) out.departmentId = 0;
            if (Array.isArray(src.departmentIds) && src.departmentIds.length) out.departmentIds = toIntList(src.departmentIds);
            if (src.field) out.field = String(src.field);
            if (src.expr && String(src.expr).trim()) out.expr = String(src.expr).trim();
        }
        return out;
    }

    function normalizeMode(mode) {
        var text = String(mode == null ? '' : mode).trim().toLowerCase();
        if (text === 'all' || text === 'and' || text === '会签') return 'all';
        if (text === 'sequential' || text === 'seq' || text === '依次' || text === '依次审批') return 'sequential';
        return 'any';
    }

    function normalizeFields(fields) {
        if (!Array.isArray(fields)) return [];
        var out = [];
        var seen = {};
        fields.forEach(function (field) {
            if (!field || field.key == null) return;
            var key = String(field.key).trim();
            if (!key || seen[key]) return;
            seen[key] = true;
            var access = String(field.access == null ? '' : field.access).trim().toLowerCase();
            if (access !== 'readonly' && access !== 'hidden') access = 'editable';
            out.push({ key: key, access: access });
        });
        return out;
    }

    function flowTypeOf(bpmnType) {
        return BPMN_TO_FLOW[bpmnType] || '';
    }

    function conditionCaption(condition) {
        if (!condition) return '';
        if (condition.expr && String(condition.expr).trim()) {
            var exprText = String(condition.expr).trim().replace(/\s+/g, ' ');
            return exprText.length > 24 ? exprText.slice(0, 23) + '…' : exprText;
        }
        var logic = String(condition.logic || '').trim().toLowerCase();
        if (logic === 'and' || logic === 'or') {
            var parts = (condition.items || []).map(conditionCaption).filter(Boolean);
            if (!parts.length) return '';
            if (parts.length === 1) return parts[0];
            return '(' + parts.join(logic === 'or' ? ' 或 ' : ' 且 ') + ')';
        }
        var field = condition.field || condition.var || '';
        if (!field) return '';
        var op = String(condition.op || 'eq').toLowerCase();
        var raw = condition.value;
        var value = Array.isArray(raw) ? raw.join(',') : raw == null ? '' : String(raw);
        return (field + ' ' + (OP_SYMBOL[op] || op) + ' ' + value).trim();
    }

    function edgeCaption(edge) {
        if (!edge) return '';
        if (edge.default) return '默认';
        return conditionCaption(edge.condition);
    }

    /** 生成合法且不重复的 BPMN id（NCName）。 */
    function assignId(raw, used) {
        var text = String(raw == null ? '' : raw).trim();
        if (!text) text = 'node';
        var id = text.replace(/[^A-Za-z0-9_.\-]/g, '_');
        if (!/^[A-Za-z_]/.test(id)) id = '_' + id;
        var base = id;
        var n = 2;
        while (used[id]) {
            id = base + '_' + (n++);
        }
        used[id] = true;
        return id;
    }

    function computeRanks(nodes, edges) {
        var rank = {};
        var indegree = {};
        var outgoing = {};
        nodes.forEach(function (node) {
            var key = String(node.key);
            rank[key] = 0;
            indegree[key] = 0;
            outgoing[key] = [];
        });
        edges.forEach(function (edge) {
            var from = String(edge.from);
            var to = String(edge.to);
            if (!outgoing[from] || indegree[to] === undefined) return;
            outgoing[from].push(to);
            indegree[to] += 1;
        });
        var queue = [];
        nodes.forEach(function (node) {
            var key = String(node.key);
            if (indegree[key] === 0) queue.push(key);
        });
        while (queue.length) {
            var key = queue.shift();
            var base = rank[key] || 0;
            (outgoing[key] || []).forEach(function (to) {
                if ((rank[to] || 0) < base + 1) rank[to] = base + 1;
                indegree[to] -= 1;
                if (indegree[to] === 0) queue.push(to);
            });
        }
        var tail = 0;
        Object.keys(rank).forEach(function (key) {
            if (rank[key] > tail) tail = rank[key];
        });
        var visited = {};
        nodes.forEach(function (node) {
            var key = String(node.key);
            if (visited[key]) return;
            // 有环或悬空的节点排到尾部，避免全部挤在第 0 列
            if (rank[key] === 0 && indegree[key] > 0) {
                tail += 1;
                rank[key] = tail;
            }
            visited[key] = true;
        });
        return rank;
    }

    function layoutPositions(nodes, edges, layout) {
        var rank = computeRanks(nodes, edges);
        var positions = {};
        var slotByRank = {};
        nodes.forEach(function (node) {
            var key = String(node.key);
            var size = NODE_SIZES[node.type] || NODE_SIZES.approve;
            var manual = layout ? layout[key] : null;
            if (manual && isFinite(manual.x) && isFinite(manual.y) && manual.x >= 0 && manual.y >= 0) {
                positions[key] = { x: Math.round(manual.x), y: Math.round(manual.y), w: size.w, h: size.h };
            }
        });
        nodes.forEach(function (node) {
            var key = String(node.key);
            if (positions[key]) return;
            var size = NODE_SIZES[node.type] || NODE_SIZES.approve;
            var r = rank[key] || 0;
            var slot = slotByRank[r] || 0;
            slotByRank[r] = slot + 1;
            positions[key] = {
                x: 80 + r * 200,
                y: 80 + slot * 130,
                w: size.w,
                h: size.h
            };
        });
        return positions;
    }

    function edgeWaypoints(from, to) {
        var fx = from.x + from.w;
        var fy = from.y + from.h / 2;
        var tx = to.x;
        var ty = to.y + to.h / 2;
        if (to.x >= from.x) {
            return [[fx, fy], [tx, ty]];
        }
        var drop = Math.max(from.y + from.h, to.y + to.h) + 40;
        return [[fx, fy], [fx + 20, drop], [tx - 20, drop], [tx, ty]];
    }

    /** FlowGraph JSON → BPMN 2.0 XML。 */
    function toBpmnXml(graph) {
        graph = graph || {};
        var nodes = Array.isArray(graph.nodes) ? graph.nodes : [];
        var edges = Array.isArray(graph.edges) ? graph.edges : [];
        var layout = graph.layout && typeof graph.layout === 'object' ? graph.layout : null;

        var used = {};
        var nodeIds = {};
        nodes.forEach(function (node, index) {
            var key = String(node.key == null || node.key === '' ? 'node' + (index + 1) : node.key);
            node.key = key;
            nodeIds[key] = assignId(key, used);
        });

        var edgeIds = [];
        var edgeByGateway = {};
        edges.forEach(function (edge, index) {
            var key = String(edge.key == null || edge.key === '' ? 'e' + (index + 1) : edge.key);
            edge.key = key;
            var id = assignId(key, used);
            edgeIds[index] = id;
        });
        edges.forEach(function (edge) {
            if (!edge.default) return;
            var from = String(edge.from);
            if (edgeByGateway[from]) return;
            edgeByGateway[from] = edge.key;
        });

        var positions = layoutPositions(nodes, edges, layout);
        var lines = [];
        lines.push('<?xml version="1.0" encoding="UTF-8"?>');
        lines.push('<bpmn:definitions xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:bpmndi="http://www.omg.org/spec/BPMN/20100524/DI" xmlns:dc="http://www.omg.org/spec/DD/20100524/DC" xmlns:di="http://www.omg.org/spec/DD/20100524/DI" xmlns:approval="http://newlife.cube/approval" id="Definitions_Approval" targetNamespace="http://newlife.cube/approval">');
        lines.push('  <bpmn:process id="Process_Approval" isExecutable="false">');

        nodes.forEach(function (node) {
            var key = String(node.key);
            var id = nodeIds[key];
            var type = String(node.type || '').trim().toLowerCase();
            var tag = FLOW_TAGS[type] || FLOW_TAGS.approve;
            var attrs = [];
            attrs.push('id="' + escapeXml(id) + '"');
            attrs.push('name="' + escapeXml(node.name == null || node.name === '' ? key : node.name) + '"');
            if (id !== key) attrs.push('approval:key="' + escapeXml(key) + '"');
            if (type === 'approve') attrs.push('approval:mode="' + escapeXml(normalizeMode(node.mode)) + '"');
            if (type === 'approve' && toInt(node.timeoutMinutes, 0) !== 0) attrs.push('approval:timeout="' + toInt(node.timeoutMinutes, 0) + '"');
            if (type === 'approve' || type === 'cc') {
                attrs.push('approval:assignee="' + escapeXml(JSON.stringify(normalizeAssignee(node.assignee))) + '"');
            }
            attrs.push('approval:fields="' + escapeXml(JSON.stringify(normalizeFields(node.fields))) + '"');
            if (type === 'exclusive' && edgeByGateway[key]) {
                var defaultKey = String(edgeByGateway[key]);
                var defaultIndex = edges.findIndex(function (e) { return String(e.key) === defaultKey; });
                if (defaultIndex >= 0) attrs.push('default="' + escapeXml(edgeIds[defaultIndex]) + '"');
            }
            lines.push('    <' + tag + ' ' + attrs.join(' ') + ' />');
        });

        edges.forEach(function (edge, index) {
            var id = edgeIds[index];
            var fromKey = String(edge.from);
            var toKey = String(edge.to);
            if (!nodeIds[fromKey] || !nodeIds[toKey]) return;
            var attrs = [];
            attrs.push('id="' + escapeXml(id) + '"');
            attrs.push('name="' + escapeXml(edgeCaption(edge)) + '"');
            attrs.push('sourceRef="' + escapeXml(nodeIds[fromKey]) + '"');
            attrs.push('targetRef="' + escapeXml(nodeIds[toKey]) + '"');
            if (id !== String(edge.key)) attrs.push('approval:key="' + escapeXml(edge.key) + '"');
            attrs.push('approval:sort="' + toInt(edge.sort, index + 1) + '"');
            attrs.push('approval:priority="' + toInt(edge.priority, 0) + '"');
            if (edge.condition) {
                attrs.push('approval:condition="' + escapeXml(JSON.stringify(edge.condition)) + '"');
            }
            lines.push('    <bpmn:sequenceFlow ' + attrs.join(' ') + ' />');
        });

        lines.push('  </bpmn:process>');
        lines.push('  <bpmndi:BPMNDiagram id="BPMNDiagram_Approval">');
        lines.push('    <bpmndi:BPMNPlane id="BPMNPlane_Approval" bpmnElement="Process_Approval">');
        nodes.forEach(function (node) {
            var key = String(node.key);
            var id = nodeIds[key];
            var p = positions[key];
            lines.push('      <bpmndi:BPMNShape id="Shape_' + escapeXml(id) + '" bpmnElement="' + escapeXml(id) + '"><dc:Bounds x="' + p.x + '" y="' + p.y + '" width="' + p.w + '" height="' + p.h + '" /></bpmndi:BPMNShape>');
        });
        edges.forEach(function (edge, index) {
            var id = edgeIds[index];
            var from = positions[String(edge.from)];
            var to = positions[String(edge.to)];
            if (!from || !to) return;
            var waypoints = edgeWaypoints(from, to).map(function (pt) {
                return '<di:waypoint x="' + pt[0] + '" y="' + pt[1] + '" />';
            }).join('');
            lines.push('      <bpmndi:BPMNEdge id="Edge_' + escapeXml(id) + '" bpmnElement="' + escapeXml(id) + '">' + waypoints + '</bpmndi:BPMNEdge>');
        });
        lines.push('    </bpmndi:BPMNPlane>');
        lines.push('  </bpmndi:BPMNDiagram>');
        lines.push('</bpmn:definitions>');
        return lines.join('\n');
    }

    function parseJsonAttr(raw) {
        if (raw == null || raw === '') return null;
        try {
            return JSON.parse(String(raw));
        } catch (err) {
            return undefined;
        }
    }

    /**
     * bpmn-js 元素适配项 → FlowGraph JSON。
     * items 每项：{ id, type, name, attrs, connection?, x?, y?, sourceId?, targetId?, isDefault? }
     */
    function fromElements(items) {
        items = Array.isArray(items) ? items : [];
        var problems = [];
        var nodes = [];
        var edges = [];
        var layout = {};
        var keyById = {};
        var nodeByKey = {};

        items.forEach(function (item) {
            if (!item || item.connection) return;
            var flowType = flowTypeOf(item.type);
            if (!flowType) {
                problems.push({ scope: 'node', key: item.id, message: '不支持的元素类型：' + (item.name || item.id) + '（' + item.type + '），请改为审批、抄送、开始、结束或网关' });
                return;
            }
            var attrs = item.attrs || {};
            var key = attrs['approval:key'] ? String(attrs['approval:key']) : String(item.id);
            keyById[item.id] = key;
        });

        items.forEach(function (item) {
            if (!item || item.connection) return;
            var flowType = flowTypeOf(item.type);
            if (!flowType) return;
            var attrs = item.attrs || {};
            var key = keyById[item.id];
            var node = { key: key, type: flowType, name: item.name ? String(item.name) : key };
            if (flowType === 'approve') node.mode = normalizeMode(attrs['approval:mode']);
            if (flowType === 'approve') {
                var timeout = toInt(attrs['approval:timeout'], 0);
                if (timeout !== 0) node.timeoutMinutes = timeout;
            }
            if (flowType === 'approve' || flowType === 'cc') {
                var assigneeRaw = attrs['approval:assignee'];
                if (assigneeRaw == null || assigneeRaw === '') {
                    node.assignee = normalizeAssignee({ type: 'applicant' });
                } else {
                    var parsedAssignee = parseJsonAttr(assigneeRaw);
                    if (parsedAssignee === undefined || parsedAssignee === null || typeof parsedAssignee !== 'object') {
                        problems.push({ scope: 'node', key: key, message: '节点「' + node.name + '」的办理人配置不是合法 JSON' });
                        node.assignee = { type: '' };
                    } else {
                        node.assignee = normalizeAssignee(parsedAssignee);
                    }
                }
            }
            var fieldsRaw = attrs['approval:fields'];
            if (fieldsRaw == null || fieldsRaw === '') {
                node.fields = [];
            } else {
                var parsedFields = parseJsonAttr(fieldsRaw);
                if (parsedFields === undefined || !Array.isArray(parsedFields)) {
                    problems.push({ scope: 'node', key: key, message: '节点「' + node.name + '」的字段权限不是合法 JSON 数组' });
                    node.fields = [];
                } else {
                    node.fields = normalizeFields(parsedFields);
                }
            }
            nodes.push(node);
            nodeByKey[key] = node;
            if (isFinite(item.x) && isFinite(item.y)) {
                layout[key] = { x: Math.round(Number(item.x) * 100) / 100, y: Math.round(Number(item.y) * 100) / 100 };
            }
        });

        var edgeIndex = 0;
        items.forEach(function (item) {
            if (!item || !item.connection) return;
            if (item.type !== 'bpmn:SequenceFlow') {
                problems.push({ scope: 'edge', key: item.id, message: '不支持的连线类型：' + item.type });
                return;
            }
            var attrs = item.attrs || {};
            var key = attrs['approval:key'] ? String(attrs['approval:key']) : String(item.id);
            var from = keyById[item.sourceId];
            var to = keyById[item.targetId];
            if (!from || !to || !nodeByKey[from] || !nodeByKey[to]) {
                problems.push({ scope: 'edge', key: key, message: '连线两端不是受支持的节点：' + key });
                return;
            }
            edgeIndex += 1;
            var edge = {
                key: key,
                from: from,
                to: to,
                sort: toInt(attrs['approval:sort'], edgeIndex),
                default: !!item.isDefault,
                priority: toInt(attrs['approval:priority'], 0)
            };
            var condRaw = attrs['approval:condition'];
            if (condRaw != null && condRaw !== '') {
                var cond = parseJsonAttr(condRaw);
                if (cond === undefined || cond === null || typeof cond !== 'object') {
                    problems.push({ scope: 'edge', key: key, message: '连线条件不是合法 JSON：' + key });
                } else {
                    edge.condition = cond;
                }
            }
            edges.push(edge);
        });

        var graph = { nodes: nodes, edges: edges };
        if (Object.keys(layout).length) graph.layout = layout;
        return { graph: graph, problems: problems };
    }

    return {
        NODE_SIZES: NODE_SIZES,
        toBpmnXml: toBpmnXml,
        fromElements: fromElements,
        edgeCaption: edgeCaption,
        conditionCaption: conditionCaption,
        flowTypeOf: flowTypeOf,
        normalizeAssignee: normalizeAssignee,
        normalizeFields: normalizeFields,
        normalizeMode: normalizeMode
    };
});

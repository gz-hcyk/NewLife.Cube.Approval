/*
 * 流程定义 BPMN 设计页交互层：bpmn-js Modeler + 属性面板 + 调用 WebApi 包既有接口。
 * 依赖：全局 BpmnJS（bpmn-modeler.production.min.js）、ApprovalBpmnCore（approval-bpmn-core.js）。
 */
(function () {
    'use strict';

    var rootEl = document.getElementById('approval-bpmn');
    if (!rootEl) return;
    var core = window.ApprovalBpmnCore;
    if (!core || !window.BpmnJS) {
        showMessage('bpmn-js 资源未加载，无法打开设计器', false);
        return;
    }

    var processId = Number(rootEl.dataset.processId || 0);
    var token = rootEl.dataset.token || '';

    var state = {
        formFields: [],
        users: [],
        roles: [],
        departments: [],
        definitionText: '',
        dirty: false,
        selected: null,
        checkResult: null
    };

    function showMessage(text, ok) {
        var el = document.getElementById('ab-message');
        if (!el) return;
        if (!text) {
            el.hidden = true;
            return;
        }
        el.textContent = text;
        el.className = 'ab-message' + (ok ? ' ok' : '');
        el.hidden = false;
    }

    function setDirty(flag) {
        state.dirty = flag;
        var el = document.getElementById('ab-dirty');
        if (el) el.hidden = !flag;
    }

    function api(action, options) {
        options = options || {};
        var headers = { 'Content-Type': 'application/json' };
        if (token) headers.Authorization = 'Bearer ' + token;
        if (options.headers) Object.keys(options.headers).forEach(function (k) { headers[k] = options.headers[k]; });
        return fetch('/api/ApprovalAdmin/Process/' + action, {
            method: options.method || 'GET',
            credentials: 'same-origin',
            headers: headers,
            body: options.body
        }).then(function (resp) {
            return resp.json().catch(function () {
                throw new Error('服务端返回了非 JSON 响应（HTTP ' + resp.status + '）');
            });
        }).then(function (body) {
            if (!body || body.code !== 0) throw new Error((body && body.message) || '请求失败');
            return body.data;
        });
    }

    // ===== bpmn-js 自定义工具箱（只暴露审批流程支持的节点类型） =====
    function ApprovalPaletteProvider(palette, create, elementFactory, handTool, lassoTool, globalConnect) {
        this._palette = palette;
        this._create = create;
        this._elementFactory = elementFactory;
        this._handTool = handTool;
        this._lassoTool = lassoTool;
        this._globalConnect = globalConnect;
        palette.registerProvider(this);
    }
    ApprovalPaletteProvider.$inject = ['palette', 'create', 'elementFactory', 'handTool', 'lassoTool', 'globalConnect'];
    ApprovalPaletteProvider.prototype.getPaletteEntries = function () {
        var self = this;
        function createAction(type, group, className, title) {
            function start(event) {
                var shape = self._elementFactory.createShape({ type: type });
                self._create.start(event, shape);
            }
            return { group: group, className: className, title: title, action: { dragstart: start, click: start } };
        }
        return {
            'hand-tool': {
                group: 'tools', className: 'bpmn-icon-hand-tool', title: '平移画布',
                action: { click: function (event) { self._handTool.activateHand(event); } }
            },
            'lasso-tool': {
                group: 'tools', className: 'bpmn-icon-lasso-tool', title: '套索选择',
                action: { click: function (event) { self._lassoTool.activateSelection(event); } }
            },
            'global-connect-tool': {
                group: 'tools', className: 'bpmn-icon-connection-multi', title: '连线（点击起点再点击终点）',
                action: { click: function (event) { self._globalConnect.start(event); } }
            },
            'create.start-event': createAction('bpmn:StartEvent', 'event', 'bpmn-icon-start-event-none', '创建开始节点'),
            'create.user-task': createAction('bpmn:UserTask', 'activity', 'bpmn-icon-user-task', '创建审批节点'),
            'create.send-task': createAction('bpmn:SendTask', 'activity', 'bpmn-icon-send-task', '创建抄送节点'),
            'create.exclusive-gateway': createAction('bpmn:ExclusiveGateway', 'gateway', 'bpmn-icon-gateway-xor', '创建排他网关'),
            'create.parallel-gateway': createAction('bpmn:ParallelGateway', 'gateway', 'bpmn-icon-gateway-parallel', '创建并行网关'),
            'create.end-event': createAction('bpmn:EndEvent', 'event', 'bpmn-icon-end-event-none', '创建结束节点')
        };
    };

    // ===== bpmn-js 自定义上下文菜单（追加节点、连线、删除，隐藏不支持的 BPMN 元素） =====
    function ApprovalContextPadProvider(contextPad, injector, eventBus, modeling, elementFactory, connect, create) {
        this._modeling = modeling;
        this._elementFactory = elementFactory;
        this._connect = connect;
        this._create = create;
        this._autoPlace = injector.get('autoPlace', false);
        contextPad.registerProvider(this);
    }
    ApprovalContextPadProvider.$inject = ['contextPad', 'injector', 'eventBus', 'modeling', 'elementFactory', 'connect', 'create'];
    ApprovalContextPadProvider.prototype.getContextPadEntries = function (element) {
        var self = this;
        var modeling = this._modeling;
        var actions = {};
        if (!element || element.type === 'label') return actions;

        function appendAction(type, className, title) {
            function appendStart(event, el) {
                var shape = self._elementFactory.createShape({ type: type });
                if (self._autoPlace) self._autoPlace.append(el, shape);
                else self._create.start(event, shape, { source: el });
            }
            return {
                group: 'model',
                className: className,
                title: title,
                action: {
                    dragstart: function (event, el) { self._create.start(event, self._elementFactory.createShape({ type: type }), { source: el }); },
                    click: appendStart
                }
            };
        }

        if (element.type === 'bpmn:SequenceFlow') {
            actions['delete'] = {
                group: 'edit', className: 'bpmn-icon-trash', title: '删除连线',
                action: { click: function (ev, el) { modeling.removeElements([el]); } }
            };
            return actions;
        }

        if (element.type === 'bpmn:EndEvent') {
            actions['delete'] = {
                group: 'edit', className: 'bpmn-icon-trash', title: '删除节点',
                action: { click: function (ev, el) { modeling.removeElements([el]); } }
            };
            return actions;
        }

        var isGateway = element.type === 'bpmn:ExclusiveGateway' || element.type === 'bpmn:ParallelGateway';
        actions['append.approve'] = appendAction('bpmn:UserTask', 'bpmn-icon-user-task', '追加审批节点');
        if (!isGateway) actions['append.cc'] = appendAction('bpmn:SendTask', 'bpmn-icon-send-task', '追加抄送节点');
        actions['append.end-event'] = appendAction('bpmn:EndEvent', 'bpmn-icon-end-event-none', '追加结束节点');
        if (!isGateway) {
            actions['append.exclusive'] = appendAction('bpmn:ExclusiveGateway', 'bpmn-icon-gateway-xor', '追加排他网关');
            actions['append.parallel'] = appendAction('bpmn:ParallelGateway', 'bpmn-icon-gateway-parallel', '追加并行网关');
        }
        actions['connect'] = {
            group: 'connect',
            className: 'bpmn-icon-connection-multi',
            title: '连线',
            action: {
                dragstart: function (event, el) { self._connect.start(event, el); },
                click: function (event, el) { self._connect.start(event, el); }
            }
        };
        actions['delete'] = {
            group: 'edit', className: 'bpmn-icon-trash', title: '删除节点',
            action: { click: function (ev, el) { modeling.removeElements([el]); } }
        };
        return actions;
    };

    var modeler = new window.BpmnJS({
        container: '#ab-canvas',
        additionalModules: [
            { paletteProvider: ['type', ApprovalPaletteProvider] },
            { contextPadProvider: ['type', ApprovalContextPadProvider] }
        ]
    });
    var modeling = modeler.get('modeling');
    var elementRegistry = modeler.get('elementRegistry');
    var selection = modeler.get('selection');
    var commandStack = modeler.get('commandStack');
    var canvas = modeler.get('canvas');

    // ===== 属性读写助手 =====
    function attrsOf(bo) { return (bo && bo.$attrs) || {}; }
    function readAssignee(bo) {
        var raw = attrsOf(bo)['approval:assignee'];
        if (!raw) return core.normalizeAssignee({ type: 'applicant' });
        try {
            return core.normalizeAssignee(JSON.parse(raw));
        } catch (e) {
            return { type: '', userIds: [], roleIds: [], level: 1, departmentId: 0, field: '' };
        }
    }
    function readMode(bo) {
        return core.normalizeMode(attrsOf(bo)['approval:mode']);
    }
    function readFields(bo) {
        var raw = attrsOf(bo)['approval:fields'];
        if (!raw) return [];
        try {
            var arr = JSON.parse(raw);
            return Array.isArray(arr) ? core.normalizeFields(arr) : [];
        } catch (e) {
            return [];
        }
    }
    function readCondition(bo) {
        var raw = attrsOf(bo)['approval:condition'];
        if (!raw) return null;
        try {
            var obj = JSON.parse(raw);
            return obj && typeof obj === 'object' ? obj : null;
        } catch (e) {
            return null;
        }
    }
    function readPriority(bo) {
        var raw = attrsOf(bo)['approval:priority'];
        var n = Number(raw);
        return isFinite(n) ? Math.trunc(n) : 0;
    }
    function readSort(bo) {
        var raw = attrsOf(bo)['approval:sort'];
        var n = Number(raw);
        return isFinite(n) ? Math.trunc(n) : 0;
    }
    function keyOfElement(el) {
        var bo = el && el.businessObject;
        var attrs = attrsOf(bo);
        return attrs['approval:key'] || (bo && bo.id) || (el && el.id);
    }
    function flowTypeOfElement(el) {
        return core.flowTypeOf(el && el.businessObject && el.businessObject.$type) || '';
    }
    function isGatewayElement(el) {
        var t = el && el.businessObject && el.businessObject.$type;
        return t === 'bpmn:ExclusiveGateway' || t === 'bpmn:ParallelGateway';
    }

    // ===== 画布元素 → FlowGraph JSON =====
    function buildGraph() {
        var items = [];
        var root = canvas.getRootElement();
        elementRegistry.filter(function (child) {
            return child !== root && child.type !== 'label' && child.parent === root && child.businessObject;
        }).forEach(function (child) {
            var bo = child.businessObject;
            if (bo.$type === 'bpmn:SequenceFlow') {
                items.push({
                    id: bo.id,
                    type: bo.$type,
                    name: bo.name || '',
                    attrs: attrsOf(bo),
                    connection: true,
                    sourceId: child.source && child.source.id,
                    targetId: child.target && child.target.id,
                    isDefault: !!(child.source && child.source.businessObject && child.source.businessObject.default === bo)
                });
            } else {
                items.push({
                    id: bo.id,
                    type: bo.$type,
                    name: bo.name || '',
                    attrs: attrsOf(bo),
                    connection: false,
                    x: child.x,
                    y: child.y
                });
            }
        });
        var result = core.fromElements(items);
        if (result.problems && result.problems.length) {
            showMessage(result.problems[0].message, false);
        }
        return result.graph;
    }

    function payload() {
        return JSON.stringify(buildGraph());
    }

    // ===== 属性面板 =====
    var panelEmpty = document.getElementById('ab-panel-empty');
    var panelForm = document.getElementById('ab-panel-form');
    var deleteBtn = document.getElementById('ab-delete');

    function h(tag, attrs, children) {
        var el = document.createElement(tag);
        if (attrs) {
            Object.keys(attrs).forEach(function (k) {
                if (k === 'text') el.textContent = attrs[k];
                else if (k === 'html') el.innerHTML = attrs[k];
                else if (k === 'on') {
                    Object.keys(attrs.on).forEach(function (evt) { el.addEventListener(evt, attrs.on[evt]); });
                } else if (k === 'checked' || k === 'disabled' || k === 'selected') {
                    el[k] = !!attrs[k];
                } else if (k === 'value') {
                    el.value = attrs[k];
                } else {
                    el.setAttribute(k, attrs[k]);
                }
            });
        }
        if (children != null) {
            (Array.isArray(children) ? children : [children]).forEach(function (child) {
                if (child == null) return;
                el.appendChild(typeof child === 'string' ? document.createTextNode(child) : child);
            });
        }
        return el;
    }

    function fieldWrap(labelText, control) {
        return h('div', { class: 'ab-field' }, [h('label', { text: labelText }), control]);
    }

    function updateProperties(el, props) {
        var clean = {};
        Object.keys(props).forEach(function (k) {
            if (props[k] !== undefined) clean[k] = props[k];
        });
        modeling.updateProperties(el, clean);
    }

    function refreshPanel() {
        var el = state.selected;
        if (!el || !el.businessObject || !elementRegistry.get(el.id)) {
            panelForm.hidden = true;
            panelEmpty.hidden = false;
            panelForm.innerHTML = '';
            deleteBtn.disabled = true;
            return;
        }
        panelEmpty.hidden = true;
        panelForm.hidden = false;
        deleteBtn.disabled = false;
        panelForm.innerHTML = '';
        if (el.type === 'bpmn:SequenceFlow') renderEdgePanel(el);
        else if (isSupportedNode(el)) renderNodePanel(el);
        else return;
        deleteBtn.disabled = false;
    }

    function isSupportedNode(el) {
        return !!flowTypeOfElement(el);
    }

    function renderNodePanel(el) {
        var bo = el.businessObject;
        var type = flowTypeOfElement(el);
        var typeLabel = { start: '开始', approve: '审批', cc: '抄送', exclusive: '排他网关', parallel: '并行网关', end: '结束' }[type] || type;

        panelForm.appendChild(h('div', { class: 'ab-section-title', text: typeLabel + '节点（' + (el.id) + '）' }));
        var nameInput = h('input', { type: 'text', value: bo.name || '' });
        nameInput.addEventListener('change', function () {
            updateProperties(el, { name: nameInput.value.trim() || keyOfElement(el) });
            setDirty(true);
        });
        panelForm.appendChild(fieldWrap('名称', nameInput));

        if (type === 'approve') {
            var modeSel = h('select');
            [['any', '或签（一人同意即过）'], ['all', '会签（全部同意）'], ['sequential', '依次审批']].forEach(function (opt) {
                modeSel.appendChild(h('option', { value: opt[0], selected: readMode(bo) === opt[0], text: opt[1] }));
            });
            modeSel.addEventListener('change', function () { updateProperties(el, { 'approval:mode': modeSel.value }); setDirty(true); });
            panelForm.appendChild(fieldWrap('处理方式', modeSel));

            var timeoutInput = h('input', { type: 'number', value: String(Number(attrsOf(bo)['approval:timeout'] || 0)) });
            timeoutInput.addEventListener('change', function () {
                var v = parseInt(timeoutInput.value, 10) || 0;
                updateProperties(el, { 'approval:timeout': v === 0 ? undefined : String(v) });
                setDirty(true);
            });
            panelForm.appendChild(fieldWrap('办理时限（分钟）', timeoutInput));
            panelForm.appendChild(h('p', { class: 'ab-hint', text: '0 表示沿用流程默认时限，-1 表示不限时；超时仅逾期提醒，不自动通过或驳回。' }));
        }

        if (type === 'approve' || type === 'cc') {
            renderAssigneeEditor(el, bo);
        } else {
            panelForm.appendChild(h('p', { class: 'ab-hint', text: '该类型节点没有办理人设置，只可配置字段权限。' }));
        }

        renderFieldsEditor(el, bo);
    }

    var ASSIGNEE_OPTIONS = [
        ['user', '指定成员'],
        ['role', '指定角色'],
        ['deptManager', '部门负责人'],
        ['applicant', '相对申请人'],
        ['initiator', '发起人'],
        ['deptMember', '指定部门成员'],
        ['subjectCounselor', '该生辅导员'],
        ['starterPick', '发起人自选'],
        ['formContact', '表单内联系人'],
        ['roleDept', '角色与部门交集'],
        ['expression', '表达式办理人']
    ];

    function renderAssigneeEditor(el, bo) {
        var assignee = readAssignee(bo);
        var container = h('div');
        var select = h('select');
        ASSIGNEE_OPTIONS.forEach(function (opt) {
            select.appendChild(h('option', { value: opt[0], selected: assignee.type === opt[0], text: opt[1] }));
        });
        container.appendChild(fieldWrap('办理人规则', select));
        var detail = h('div');
        container.appendChild(detail);

        function write() {
            updateProperties(el, { 'approval:assignee': JSON.stringify(assignee) });
            setDirty(true);
        }

        function renderDetail() {
            detail.innerHTML = '';
            var t = assignee.type;
            if (t === 'user') {
                var box = h('div', { class: 'ab-checks' });
                state.users.forEach(function (u) {
                    var cb = h('input', { type: 'checkbox', checked: (assignee.userIds || []).indexOf(u.id) >= 0 });
                    cb.addEventListener('change', function () {
                        var list = (assignee.userIds || []).slice();
                        if (cb.checked) { if (list.indexOf(u.id) < 0) list.push(u.id); }
                        else list = list.filter(function (x) { return x !== u.id; });
                        assignee.userIds = list;
                        write();
                    });
                    box.appendChild(h('label', null, [cb, ' ' + (u.name || ('用户' + u.id))]));
                });
                detail.appendChild(fieldWrap('指定成员', box));
            } else if (t === 'role' || t === 'roleDept') {
                var rbox = h('div', { class: 'ab-checks' });
                state.roles.forEach(function (r) {
                    var cb = h('input', { type: 'checkbox', checked: (assignee.roleIds || []).indexOf(r.id) >= 0 });
                    cb.addEventListener('change', function () {
                        var list = (assignee.roleIds || []).slice();
                        if (cb.checked) { if (list.indexOf(r.id) < 0) list.push(r.id); }
                        else list = list.filter(function (x) { return x !== r.id; });
                        assignee.roleIds = list;
                        write();
                    });
                    rbox.appendChild(h('label', null, [cb, ' ' + r.name]));
                });
                detail.appendChild(fieldWrap('角色', rbox));
            }
            if (t === 'deptManager') {
                var level = h('input', { type: 'number', min: '1', value: String(assignee.level || 1) });
                level.addEventListener('change', function () {
                    assignee.level = Math.max(1, parseInt(level.value, 10) || 1);
                    write();
                });
                detail.appendChild(fieldWrap('上溯层级（1 = 发起人部门）', level));
            }
            if (t === 'deptMember' || t === 'roleDept') {
                var deptSel = h('select');
                deptSel.appendChild(h('option', { value: '0', text: '请选择部门' }));
                state.departments.forEach(function (d) {
                    deptSel.appendChild(h('option', { value: String(d.id), selected: Number(assignee.departmentId || 0) === d.id, text: d.name }));
                });
                deptSel.addEventListener('change', function () {
                    assignee.departmentId = parseInt(deptSel.value, 10) || 0;
                    write();
                });
                detail.appendChild(fieldWrap('部门', deptSel));
            }
            if (t === 'formContact' || (t === 'subjectCounselor' && assignee.field)) {
                var fieldSel = h('select');
                fieldSel.appendChild(h('option', { value: '', text: t === 'formContact' ? '请选择表单字段' : '（沿用辅导员字段，可不选）' }));
                state.formFields.forEach(function (f) {
                    fieldSel.appendChild(h('option', { value: f.key, selected: assignee.field === f.key, text: (f.label || f.key) + '（' + f.key + '）' }));
                });
                fieldSel.addEventListener('change', function () {
                    if (fieldSel.value) assignee.field = fieldSel.value;
                    else delete assignee.field;
                    write();
                });
                detail.appendChild(fieldWrap('表单字段', fieldSel));
            }
            if (t === 'expression') {
                var exprInput = h('textarea', { rows: '3', placeholder: '表达式返回用户编号，例如 approverId 或 [approverId, deputyId]' });
                exprInput.value = assignee.expr || '';
                exprInput.addEventListener('change', function () {
                    if (exprInput.value.trim()) assignee.expr = exprInput.value.trim();
                    else delete assignee.expr;
                    write();
                });
                detail.appendChild(fieldWrap('办理人表达式', exprInput));
                detail.appendChild(h('p', { class: 'ab-hint', text: '纯表达式，不能查库；返回用户编号（单个、数组或逗号分隔）。' }));
            }
            if (t === 'applicant' || t === 'initiator') {
                detail.appendChild(h('p', { class: 'ab-hint', text: t === 'initiator'
                    ? '「发起人」办理：待办派给发起操作人（代发起时为代发起人，不读业务主体）。'
                    : '「相对申请人」办理：待办派给发起操作人（代发起时为代发起人）。' }));
            }
            if (t === 'starterPick') {
                detail.appendChild(h('p', { class: 'ab-hint', text: '发起时由发起人自选办理人。' }));
            }
        }

        select.addEventListener('change', function () {
            assignee.type = select.value;
            // 切换规则时清掉与旧规则不相关的参数，避免脏配置误导
            if (assignee.type !== 'user') assignee.userIds = [];
            if (assignee.type !== 'role' && assignee.type !== 'roleDept') assignee.roleIds = [];
            if (assignee.type !== 'deptMember' && assignee.type !== 'roleDept') assignee.departmentId = 0;
            if (assignee.type !== 'formContact') delete assignee.field;
            if (assignee.type !== 'expression') delete assignee.expr;
            else if (!assignee.expr) assignee.expr = '';
            write();
            renderDetail();
        });

        renderDetail();
        panelForm.appendChild(container);
    }

    function renderFieldsEditor(el, bo) {
        panelForm.appendChild(h('div', { class: 'ab-section-title', text: '字段权限' }));
        if (!state.formFields.length) {
            panelForm.appendChild(h('p', { class: 'ab-hint', text: '流程绑定的表单尚未发布或没有字段，暂不能配置字段权限。' }));
            return;
        }
        var current = readFields(bo);
        var map = {};
        current.forEach(function (f) { map[f.key] = f.access; });
        var table = h('table', { class: 'ab-field-table' });
        var thead = h('thead', null, h('tr', null, [h('th', { text: '字段' }), h('th', { text: '权限' })]));
        var tbody = h('tbody');
        state.formFields.forEach(function (f) {
            var value = map[f.key] || 'editable';
            var sel = h('select');
            [['editable', '可编辑'], ['readonly', '只读'], ['hidden', '隐藏']].forEach(function (opt) {
                sel.appendChild(h('option', { value: opt[0], selected: value === opt[0], text: opt[1] }));
            });
            sel.addEventListener('change', function () {
                var fields = readFields(bo).slice();
                var found = false;
                fields.forEach(function (item) { if (item.key === f.key) { item.access = sel.value; found = true; } });
                if (!found) fields.push({ key: f.key, access: sel.value });
                updateProperties(el, { 'approval:fields': JSON.stringify(fields) });
                setDirty(true);
            });
            tbody.appendChild(h('tr', null, [h('td', { text: f.label || f.key }), h('td', null, sel)]));
        });
        table.appendChild(thead);
        table.appendChild(tbody);
        panelForm.appendChild(table);
    }

    // ===== 连线属性面板 =====
    var OP_OPTIONS = [['eq', '等于'], ['ne', '不等于'], ['gt', '大于'], ['ge', '大于等于'], ['lt', '小于'], ['le', '小于等于'], ['in', '属于']];
    var OP_SYMBOL = { eq: '=', ne: '≠', gt: '>', ge: '≥', gte: '≥', lt: '<', le: '≤', lte: '≤', in: '∈' };

    function storedValue(v) {
        if (Array.isArray(v)) return v.map(function (x) { return x == null ? '' : String(x); }).join(',');
        return v == null ? '' : String(v);
    }
    function conditionValue(op, text) {
        var trimmed = String(text == null ? '' : text).trim();
        if (op === 'in') {
            if (trimmed.charAt(0) === '[') {
                try { var parsed = JSON.parse(trimmed); if (Array.isArray(parsed)) return parsed; } catch (e) { /* fall through */ }
            }
            return trimmed.split(/[,，]/).map(function (p) { return p.trim(); }).filter(Boolean).map(function (p) {
                var n = Number(p);
                return !isNaN(n) && String(n) === p ? n : p;
            });
        }
        if (trimmed === '') return '';
        var number = Number(trimmed);
        return !isNaN(number) && String(number) === trimmed ? number : trimmed;
    }
    function captionOf(condition) {
        if (!condition) return '';
        if (condition.expr && String(condition.expr).trim()) {
            var exprText = String(condition.expr).trim().replace(/\s+/g, ' ');
            return exprText.length > 24 ? exprText.slice(0, 23) + '…' : exprText;
        }
        var logic = String(condition.logic || '').toLowerCase();
        if (logic === 'and' || logic === 'or') {
            var parts = (condition.items || []).map(captionOf).filter(Boolean);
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

    function renderEdgePanel(el) {
        var bo = el.businessObject;
        var sourceEl = el.source;
        var sourceType = flowTypeOfElement(sourceEl);
        var isExclusive = sourceType === 'exclusive';
        var isDefault = !!(sourceEl && sourceEl.businessObject && sourceEl.businessObject.default === bo);

        panelForm.appendChild(h('div', { class: 'ab-section-title', text: '连线（' + el.id + '）' }));
        panelForm.appendChild(h('p', {
            class: 'ab-hint',
            text: (sourceEl && sourceEl.businessObject && sourceEl.businessObject.name || sourceEl.id) + ' → ' +
                (el.target && el.target.businessObject && el.target.businessObject.name || el.target.id) +
                '（优先 ' + readPriority(bo) + '，排序 ' + readSort(bo) + '）'
        }));

        if (!isExclusive) {
            panelForm.appendChild(h('p', { class: 'ab-hint', text: '只有从排他网关出发的连线才有条件和默认出线设置。' }));
            return;
        }

        var defaultCb = h('input', { type: 'checkbox', checked: isDefault });
        defaultCb.addEventListener('change', function () {
            if (defaultCb.checked) {
                updateProperties(sourceEl, { default: bo });
                // 其它出线不再默认由网关 default 指针决定，自动恢复为普通出线
            } else if (isDefault) {
                updateProperties(sourceEl, { default: undefined });
            }
            updateEdgeLabel(el);
            setDirty(true);
            refreshPanel();
        });
        panelForm.appendChild(h('label', null, [defaultCb, ' 默认出线（其他条件都不成立时走这条）']));

        var condition = readCondition(bo);
        var logic = 'single';
        if (condition) {
            if (condition.expr && String(condition.expr).trim()) logic = 'expr';
            else {
                var cl = String(condition.logic || '').toLowerCase();
                if (cl === 'and' || cl === 'or') logic = cl;
            }
        }
        if (isDefault) {
            panelForm.appendChild(h('p', { class: 'ab-hint', text: '默认出线不需要条件。' }));
            return;
        }

        var logicWrap = h('div', { class: 'ab-field' });
        logicWrap.appendChild(h('label', { text: '条件写法' }));
        var logicSel = h('select');
        [['single', '单条件'], ['and', '全部满足（且）'], ['or', '任一满足（或）'], ['expr', '表达式']].forEach(function (opt) {
            logicSel.appendChild(h('option', { value: opt[0], selected: logic === opt[0], text: opt[1] }));
        });
        logicWrap.appendChild(logicSel);
        panelForm.appendChild(logicWrap);

        var condWrap = h('div');
        panelForm.appendChild(condWrap);

        function currentModel() {
            if (!condition) return logic === 'single'
                ? { field: '', op: 'eq', value: '' }
                : logic === 'expr' ? { expr: '' } : { items: [{ field: '', op: 'eq', value: '' }, { field: '', op: 'eq', value: '' }] };
            if (logic === 'expr') return { expr: String(condition.expr || '') };
            if (logic === 'single') {
                if (Array.isArray(condition.items)) {
                    return condition.items[0] || { field: '', op: 'eq', value: '' };
                }
                return condition;
            }
            var items = Array.isArray(condition.items) ? condition.items.slice() : (condition.field ? [condition] : []);
            if (!items.length) items = [{ field: '', op: 'eq', value: '' }];
            return { items: items };
        }

        function writeCondition(next) {
            condition = next;
            if (next == null) updateProperties(el, { 'approval:condition': undefined });
            else updateProperties(el, { 'approval:condition': JSON.stringify(next) });
            updateEdgeLabel(el);
            setDirty(true);
        }

        function buildPayload() {
            var model = currentModel();
            if (logic === 'expr') {
                var text = String(model.expr || '').trim();
                return text ? { expr: text } : null;
            }
            if (logic === 'single') {
                if (!model.field) return null;
                var op = model.op || 'eq';
                return { field: model.field, op: op, value: conditionValue(op, model.value) };
            }
            var items = (model.items || []).filter(function (it) { return it.field; }).map(function (it) {
                var op = it.op || 'eq';
                return { field: it.field, op: op, value: conditionValue(op, it.value) };
            });
            if (!items.length) return null;
            return items.length === 1 ? items[0] : { logic: logic, items: items };
        }

        function renderCond() {
            condWrap.innerHTML = '';
            var model = currentModel();
            var fieldOpts = state.formFields.map(function (f) { return { key: f.key, label: f.label || f.key }; });

            function fieldSelect(value) {
                var sel = h('select');
                sel.appendChild(h('option', { value: '', text: '选择表单字段' }));
                fieldOpts.forEach(function (f) {
                    sel.appendChild(h('option', { value: f.key, selected: value === f.key, text: f.label + '（' + f.key + '）' }));
                });
                return sel;
            }
            function opSelect(value) {
                var sel = h('select');
                OP_OPTIONS.forEach(function (o) {
                    sel.appendChild(h('option', { value: o[0], selected: (value || 'eq') === o[0], text: o[1] }));
                });
                return sel;
            }

            if (logic === 'expr') {
                var exprInput = h('textarea', { rows: '3', placeholder: "例如 days >= 3 && leaveType == 'personal'" });
                exprInput.value = model.expr || '';
                exprInput.addEventListener('change', function () { model.expr = exprInput.value; writeCondition(buildPayload()); });
                condWrap.appendChild(fieldWrap('表达式', exprInput));
                condWrap.appendChild(h('p', { class: 'ab-hint', text: '可引用表单字段与 applicant / initiator / instance；支持 IF、AND、OR、INCLUDES、DAYS、SUM 等函数。' }));
                return;
            }

            if (logic === 'single') {
                var fsel = fieldSelect(model.field || '');
                var osel = opSelect(model.op);
                var vinput = h('input', { type: 'text', value: storedValue(model.value), placeholder: '比较值，例如 3 或 病假；属于 用逗号分隔' });
                fsel.addEventListener('change', function () { model.field = fsel.value; writeCondition(buildPayload()); });
                osel.addEventListener('change', function () { model.op = osel.value; writeCondition(buildPayload()); });
                vinput.addEventListener('change', function () { model.value = conditionValue(osel.value, vinput.value); writeCondition(buildPayload()); });
                condWrap.appendChild(fieldWrap('表单字段', fsel));
                condWrap.appendChild(fieldWrap('比较', osel));
                condWrap.appendChild(fieldWrap('比较值', vinput));
                return;
            }

            var list = h('div');
            model.items.forEach(function (item, index) {
                var itemBox = h('div', { class: 'ab-cond-item' });
                var fsel = fieldSelect(item.field || '');
                var osel = opSelect(item.op);
                var vinput = h('input', { type: 'text', value: storedValue(item.value), placeholder: '比较值' });
                fsel.addEventListener('change', function () { item.field = fsel.value; writeCondition(buildPayload()); });
                osel.addEventListener('change', function () { item.op = osel.value; writeCondition(buildPayload()); });
                vinput.addEventListener('change', function () { item.value = conditionValue(osel.value, vinput.value); writeCondition(buildPayload()); });
                itemBox.appendChild(fieldWrap('字段', fsel));
                itemBox.appendChild(fieldWrap('比较', osel));
                itemBox.appendChild(fieldWrap('比较值', vinput));
                var rm = h('button', { type: 'button', class: 'ab-btn ab-btn-danger', text: '移除子条件' });
                rm.addEventListener('click', function () {
                    model.items.splice(index, 1);
                    writeCondition(buildPayload());
                    renderCond();
                });
                itemBox.appendChild(rm);
                list.appendChild(itemBox);
            });
            condWrap.appendChild(list);
            var addBtn = h('button', { type: 'button', class: 'ab-btn', text: '添加子条件' });
            addBtn.addEventListener('click', function () {
                model.items.push({ field: '', op: 'eq', value: '' });
                writeCondition(buildPayload());
                renderCond();
            });
            condWrap.appendChild(addBtn);
        }

        logicSel.addEventListener('change', function () {
            logic = logicSel.value;
            var old = condition;
            if (logic === 'single') {
                if (old && Array.isArray(old.items)) condition = old.items[0] || null;
                else if (old && old.expr) condition = null;
                else condition = old;
            } else if (logic === 'expr') {
                condition = { expr: old && old.expr ? old.expr : '' };
            } else {
                condition = { logic: logic, items: [old && old.field ? old : { field: '', op: 'eq', value: '' }, { field: '', op: 'eq', value: '' }] };
            }
            writeCondition(buildPayload());
            renderCond();
        });

        // 面板重绘后保持条件对象与当前逻辑形态一致
        if (logic !== 'single' && logic !== 'expr' && condition && !condition.items && condition.field) {
            condition = { logic: logic, items: [condition] };
        }

        renderCond();

        var priorityInput = h('input', { type: 'number', value: String(readPriority(bo)) });
        priorityInput.addEventListener('change', function () {
            updateProperties(el, { 'approval:priority': String(parseInt(priorityInput.value, 10) || 0) });
            setDirty(true);
        });
        panelForm.appendChild(fieldWrap('优先级（数字小的先判断）', priorityInput));
    }

    function updateEdgeLabel(connectionEl) {
        if (!connectionEl || connectionEl.type !== 'bpmn:SequenceFlow') return;
        var bo = connectionEl.businessObject;
        var sourceEl = connectionEl.source;
        var isDefault = !!(sourceEl && sourceEl.businessObject && sourceEl.businessObject.default === bo);
        var label = isDefault ? '默认' : captionOf(readCondition(bo));
        updateProperties(connectionEl, { name: label });
    }

    // ===== 事件绑定 =====
    modeler.on('selection.changed', function (event) {
        var sel = event.newSelection && event.newSelection[0];
        state.selected = sel || null;
        refreshPanel();
    });

    modeler.on('element.changed', function (event) {
        if (state.selected && event.element && event.element.id === state.selected.id) {
            // 避免属性面板输入过程中被重置焦点：只在数量或外部变更时刷新不必要；简单处理——名称变更刷新
            if (event.element.type === 'bpmn:SequenceFlow') return;
        }
    });

    modeler.on('commandStack.changed', function () {
        setDirty(true);
        var undoBtn = document.getElementById('ab-undo');
        var redoBtn = document.getElementById('ab-redo');
        if (undoBtn) undoBtn.disabled = !commandStack.canUndo();
        if (redoBtn) redoBtn.disabled = !commandStack.canRedo();
        if (state.selected && !elementRegistry.get(state.selected.id)) {
            state.selected = null;
            refreshPanel();
        }
    });

    // ===== 顶部按钮 =====
    document.getElementById('ab-undo').addEventListener('click', function () { commandStack.undo(); });
    document.getElementById('ab-redo').addEventListener('click', function () { commandStack.redo(); });
    document.getElementById('ab-fit').addEventListener('click', function () { canvas.zoom('fit-viewport'); });
    document.getElementById('ab-delete').addEventListener('click', function () {
        if (state.selected) modeling.removeElements([state.selected]);
    });

    window.addEventListener('keydown', function (event) {
        var t = event.target;
        if (t && (t.tagName === 'INPUT' || t.tagName === 'TEXTAREA' || t.tagName === 'SELECT')) return;
        if ((event.ctrlKey || event.metaKey) && !event.shiftKey && event.key.toLowerCase() === 'z') {
            event.preventDefault();
            commandStack.undo();
        } else if ((event.ctrlKey || event.metaKey) && event.shiftKey && event.key.toLowerCase() === 'z') {
            event.preventDefault();
            commandStack.redo();
        }
    });

    // ===== 校验 / 保存 / 发布 =====
    var errorsEl = document.getElementById('ab-errors');
    document.getElementById('ab-validate').addEventListener('click', function () {
        api('ValidateDesign', { method: 'POST', body: JSON.stringify({ id: processId, content: payload() }) })
            .then(function (data) {
                state.checkResult = data;
                errorsEl.innerHTML = '';
                if (data.valid) {
                    errorsEl.hidden = true;
                    showMessage('校验通过，可以保存或发布。', true);
                    return;
                }
                showMessage('校验发现 ' + data.errors.length + ' 个问题', false);
                data.errors.forEach(function (err) {
                    var tag = err.scope === 'node' ? ('节点 ' + (err.key || '未命名')) : err.scope === 'edge' ? ('连线 ' + err.key) : '整体';
                    var li = h('li', null, [
                        h('span', { class: 'ab-err-tag ' + err.scope, text: tag }),
                        h('span', { text: err.message })
                    ]);
                    li.addEventListener('click', function () {
                        var target = findElementByKey(err.scope === 'node' ? err.key : err.key);
                        if (target) {
                            selection.select(target);
                            canvas.scrollToElement(target, { top: 40, left: 40 });
                        }
                    });
                    errorsEl.appendChild(li);
                });
                errorsEl.hidden = false;
            })
            .catch(function (err) { showMessage(err.message || '校验失败', false); });
    });

    function findElementByKey(key) {
        if (!key) return null;
        return elementRegistry.filter(function (el) {
            if (!el.businessObject) return false;
            var attrs = attrsOf(el.businessObject);
            return attrs['approval:key'] === key || el.businessObject.id === key || el.id === key;
        })[0] || null;
    }

    function saveDraft() {
        return api('SaveDesign', { method: 'POST', body: JSON.stringify({ id: processId, content: payload() }) });
    }

    document.getElementById('ab-save').addEventListener('click', function () {
        showMessage('正在保存草稿…', true);
        saveDraft().then(function () {
            setDirty(false);
            showMessage('草稿已保存', true);
        }).catch(function (err) { showMessage(err.message || '保存失败', false); });
    });

    document.getElementById('ab-publish').addEventListener('click', function () {
        if (!confirm('发布后当前草稿将升级为不可变版本，确定发布？')) return;
        showMessage('正在保存并发布…', true);
        saveDraft()
            .then(function () { return api('Publish', { method: 'POST', body: JSON.stringify({ id: processId }) }); })
            .then(function (data) {
                setDirty(false);
                showMessage('已发布为 v' + (data && data.version), true);
            })
            .catch(function (err) { showMessage(err.message || '发布失败', false); });
    });

    // ===== 试算办理人 =====
    var previewDialog = document.getElementById('ab-preview-dialog');
    var previewUserSel = document.getElementById('ab-preview-user');
    var previewResult = document.getElementById('ab-preview-result');

    function openPreview() {
        previewUserSel.innerHTML = '';
        state.users.forEach(function (u) {
            previewUserSel.appendChild(h('option', { value: String(u.id), text: (u.name || ('用户' + u.id)) + '（' + u.id + '）' }));
        });
        previewResult.innerHTML = '';
        previewDialog.hidden = false;
    }
    document.getElementById('ab-preview').addEventListener('click', openPreview);
    document.getElementById('ab-preview-close').addEventListener('click', function () { previewDialog.hidden = true; });
    document.getElementById('ab-preview-run').addEventListener('click', function () {
        var applicantUserId = parseInt(previewUserSel.value, 10) || 0;
        if (!applicantUserId) { showMessage('请选择模拟申请人', false); return; }
        var formData = {};
        var counselor = parseInt(document.getElementById('ab-preview-counselor').value, 10);
        if (counselor > 0) formData.counselorUserId = counselor;
        var contact = parseInt(document.getElementById('ab-preview-contact').value, 10);
        if (contact > 0) {
            var contactFields = [];
            elementRegistry.filter(function (el) {
                return el.businessObject && (el.businessObject.$type === 'bpmn:UserTask' || el.businessObject.$type === 'bpmn:SendTask');
            }).forEach(function (el) {
                var rule = readAssignee(el.businessObject);
                if (rule.type === 'formContact' && rule.field) contactFields.push(rule.field);
            });
            (contactFields.length ? contactFields : ['contactUserId']).forEach(function (f) { formData[f] = contact; });
        }
        previewResult.innerHTML = '<p class="ab-hint">试算中…</p>';
        api('PreviewAssignees', {
            method: 'POST',
            body: JSON.stringify({
                id: processId,
                content: payload(),
                applicantUserId: applicantUserId,
                formData: JSON.stringify(formData)
            })
        }).then(function (data) {
            previewResult.innerHTML = '';
            (data.nodes || []).forEach(function (row) {
                var box = h('div', { class: 'ab-preview-node' + (row.warning ? ' warn' : '') });
                var head = h('div', { class: 'ab-preview-head' }, [
                    h('span', { class: 'ab-preview-name', text: row.nodeName || row.nodeKey }),
                    h('span', { class: 'ab-preview-type', text: row.type === 'approve' ? '审批' : '抄送' })
                ]);
                if (row.warning) head.appendChild(h('span', { class: 'ab-preview-warning', text: row.warning }));
                box.appendChild(head);
                var users = h('div', { class: 'ab-preview-users' });
                (row.users || []).forEach(function (u) {
                    users.appendChild(h('span', { class: 'ab-preview-user', text: u.name }));
                });
                if (!(row.users || []).length && !row.warning) users.appendChild(h('span', { class: 'ab-hint', text: '（无人）' }));
                box.appendChild(users);
                previewResult.appendChild(box);
            });
        }).catch(function (err) { previewResult.innerHTML = '<div class="ab-message">' + (err.message || '试算失败') + '</div>'; });
    });

    // ===== 初始化 =====
    api('Design?id=' + processId).then(function (design) {
        state.formFields = design.formFields || [];
        state.users = design.users || [];
        state.roles = design.roles || [];
        state.departments = design.departments || [];
        state.definitionText = design.definition || '{"nodes":[],"edges":[]}';
        var graph;
        try { graph = JSON.parse(state.definitionText); } catch (e) { graph = { nodes: [], edges: [] }; }
        var xml = core.toBpmnXml(graph);
        return modeler.importXML(xml);
    }).then(function () {
        setDirty(false);
        var undoBtn = document.getElementById('ab-undo');
        var redoBtn = document.getElementById('ab-redo');
        if (undoBtn) undoBtn.disabled = true;
        if (redoBtn) redoBtn.disabled = true;
        try { canvas.zoom('fit-viewport'); } catch (e) { /* ignore */ }
    }).catch(function (err) {
        showMessage('加载流程定义失败：' + (err && err.message ? err.message : err), false);
        console.error(err);
    });
})();

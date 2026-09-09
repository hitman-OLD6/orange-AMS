window.__ModuleLoader__.load({
	id: "dsh-delegation",
	factory: (require) => {
		var module = { exports: {} };
		var exports = module.exports;
		Object.defineProperty(exports, Symbol.toStringTag, { value: "Module" });
		var __createBinding = (this && this.__createBinding) || (Object.create ? (function(o, m, k, k2) {
			if (k2 === undefined) k2 = k;
			var desc = Object.getOwnPropertyDescriptor(m, k);
			if (!desc || ("get" in desc ? !m.__esModule : desc.writable || desc.configurable)) {
				desc = { enumerable: true, get: function() { return m[k]; } };
			}
			Object.defineProperty(o, k2, desc);
		}) : (function(o, m, k, k2) {
			if (k2 === undefined) k2 = k;
			o[k2] = m[k];
		}));
		var __setModuleDefault = (this && this.__setModuleDefault) || (Object.create ? (function(o, v) {
			Object.defineProperty(o, "default", { enumerable: true, value: v });
		}) : function(o, v) {
			o["default"] = v;
		});
		var __importStar = (this && this.__importStar) || (function () {
			var ownKeys = function(o) {
				ownKeys = Object.getOwnPropertyNames || function (o) {
					var ar = [];
					for (var k in o) if (Object.prototype.hasOwnProperty.call(o, k)) ar[ar.length] = k;
					return ar;
				};
				return ownKeys(o);
			};
			return function(mod) {
				if (mod && mod.__esModule) return mod;
				var result = {};
				if (mod != null) for (var k = ownKeys(mod), i = 0; i < k.length; i++) if (k[i] !== "default") __createBinding(result, mod, k[i]);
				__setModuleDefault(result, mod);
				return result;
			};
		})();
		Object.defineProperty(exports, "__esModule", { value: true });
		exports.NS = exports.inject = void 0;
		exports.apply = apply;
		/** 跟随 overlay（client 半）：全局悬浮开关 + 待答会话聚焦（从 dsh-grill-orchestrator 迁移，S10）。 */
		const React = __importStar(require("react"));
		exports.inject = ['slots', 'sessions', 'locale', 'settingsScope'];
		exports.NS = 'ui.delegationFollow';
		function apply(ctx) {
			ctx.effect(() => ctx.locale.register(exports.NS, {
				zh: {
					label: '委托问答',
					follow: '跟随提问',
					followHint: '开启后自动聚焦最早有待答提问的会话，逐题弹问推进；手动切换会话即停止。',
					queues: '待答会话',
					empty: '当前没有待答的提问。',
					sessionLabel: '会话',
					question: '有待答提问',
					settingsTitle: '对齐作答模式',
					settingsDesc: '对齐提问由谁作答：user-led=GUI 逐题弹问真实用户；temp-agent-led=临时父克隆静默代答（嵌套边界自动降级此模式）。',
					modeUserLed: '用户主导',
					modeTempLed: '临时父代答',
					settingsUnavailable: '设置不可用。',
					settingsLoading: '加载中…',
				},
				en: {
					label: 'delegation qa',
					follow: 'Follow questions',
					followHint: 'Auto-focuses the earliest session with a pending question; switching sessions stops following.',
					queues: 'Pending sessions',
					empty: 'No pending questions.',
					sessionLabel: 'Session',
					question: 'Has a pending question',
					settingsTitle: 'Alignment answer mode',
					settingsDesc: 'Who answers alignment questions: user-led asks the real user via GUI; temp-agent-led uses a temp-parent clone (nested edges always fall back to it).',
					modeUserLed: 'User-led',
					modeTempLed: 'Temp-parent',
					settingsUnavailable: 'Settings unavailable.',
					settingsLoading: 'Loading…',
				},
			}), 'delegation-follow: dictionaries');
			const t = ctx.locale.bind(exports.NS);
			const sessionsList = ctx.sessions.list;
			let state = { follow: false, questionSessions: [], labels: {}, autoOpened: null };
			const listeners = new Set();
			function compute() {
				const snap = sessionsList.getSnapshot();
				const byId = (snap && snap.byId) || {};
				const ids = (snap && snap.ids) || [];
				const questionSessions = ids.filter((id) => {
					const s = byId[id];
					return s && s.pendingInteraction === 'question';
				});
				const labels = {};
				for (const id of questionSessions) {
					const s = byId[id];
					labels[id] = (s && typeof s.title === 'string' && s.title) ? s.title : id.slice(0, 12) + '…';
				}
				return { follow: state.follow, questionSessions, labels, autoOpened: state.autoOpened };
			}
			function emit() {
				for (const l of [...listeners])
					l();
			}
			function getSnapshot() {
				return state;
			}
			function subscribe(l) {
				listeners.add(l);
				if (listeners.size === 1)
					offSessions();
				return () => {
					listeners.delete(l);
				};
			}
			function applyAutoFocus(s) {
				if (!s.follow || s.questionSessions.length === 0) {
					if (s.autoOpened !== null) {
						state = { ...s, autoOpened: null };
					}
					return;
				}
				const current = sessionsList.getSnapshot()?.current;
				const target = s.questionSessions[0];
				if (target !== s.autoOpened) {
					state = { ...s, autoOpened: target };
					try {
						ctx.sessions.open(target);
					}
					catch (e) {
						// 会话尚不可见：下一轮快照重试
					}
				}
				else if (s.autoOpened === current) {
					// 已聚焦，无事
				}
			}
			let lastCurrent;
			function refresh() {
				const snap = sessionsList.getSnapshot();
				const cur = snap && snap.current;
				if (state.follow && state.autoOpened !== null && lastCurrent === state.autoOpened && cur !== state.autoOpened && cur !== undefined) {
					state = { ...compute(), follow: false, autoOpened: null };
				}
				else {
					state = compute();
					applyAutoFocus(state);
				}
				lastCurrent = cur;
				emit();
			}
			const offSessions = sessionsList.subscribe(refresh);
			ctx.effect(() => offSessions, 'delegation-follow: sessions watch');
			refresh();
			const api = {
				subscribe,
				getSnapshot,
				toggleFollow() {
					const next = !state.follow;
					state = { ...compute(), follow: next };
					if (next)
						applyAutoFocus(state);
					emit();
				},
			};
			const settingsScope = ctx.settingsScope;
			let modeScope;
			try {
				modeScope = settingsScope.bind({ namespace: 'delegation' });
			}
			catch (e) {
				modeScope = undefined;
			}
			ctx.slots.inject('settings.plugin.item', () => ctx.slots.register({
				name: 'settings.plugin.item',
				id: 'delegation',
				order: 40,
				locale: exports.NS,
				inject: () => ({ scope: modeScope, t }),
			}, GrillSettingsCard));
			ctx.slots.inject('shell.overlay', () => ctx.slots.register({
				name: 'shell.overlay',
				id: 'delegation-follow',
				order: 10,
				label: () => t('label'),
				locale: exports.NS,
				inject: () => ({ api, t, open: (id) => { try {
					ctx.sessions.open(id);
				}
				catch (e) { /* ignore */ } } }),
			}, FollowOverlay));
		}
		function GrillSettingsCard(props) {
			const { scope, t } = props;
			const snap = React.useSyncExternalStore(scope ? scope.subscribe.bind(scope) : (() => () => { }), scope ? scope.getSnapshot.bind(scope) : (() => ({ status: 'unavailable' })));
			if (!scope) {
				return React.createElement('p', { style: { fontSize: 13, color: 'var(--dsw-alias-label-tertiary)' } }, t('settingsUnavailable'));
			}
			if (snap.status === 'loading') {
				return React.createElement('p', { style: { fontSize: 13, color: 'var(--dsw-alias-label-tertiary)' } }, t('settingsLoading'));
			}
			if (snap.status === 'unavailable') {
				return React.createElement('p', { style: { fontSize: 13, color: 'var(--dsw-alias-label-tertiary)' } }, t('settingsUnavailable'));
			}
			const mode = snap.value && typeof snap.value.mode === 'string' ? snap.value.mode : 'user-led';
			const seg = {
				display: 'inline-flex', borderRadius: 8, overflow: 'hidden',
				border: '1px solid var(--dsw-alias-border-l2)', background: 'var(--dsw-alias-bg-layer-3)',
			};
			const btn = (m) => ({
				font: 'inherit', fontSize: 13, lineHeight: '34px', cursor: snap.writable ? 'pointer' : 'default',
				border: 'none', background: mode === m ? 'var(--dsw-alias-state-business-primary)' : 'transparent',
				color: mode === m ? '#fff' : 'var(--dsw-alias-label-secondary)', padding: '0 14px',
			});
			return React.createElement('div', { style: { display: 'flex', flexDirection: 'column', gap: 8, padding: '12px 0' } }, React.createElement('div', { style: { fontSize: 14, fontWeight: 600, color: 'var(--dsw-alias-label-primary)' } }, t('settingsTitle')), React.createElement('p', { style: { fontSize: 12, color: 'var(--dsw-alias-label-tertiary)', margin: 0, lineHeight: 1.6 } }, t('settingsDesc')), React.createElement('div', { style: seg }, React.createElement('button', { type: 'button', style: btn('user-led'), disabled: !snap.writable, onClick: () => void scope.set('mode', 'user-led') }, t('modeUserLed')), React.createElement('button', { type: 'button', style: btn('temp-agent-led'), disabled: !snap.writable, onClick: () => void scope.set('mode', 'temp-agent-led') }, t('modeTempLed'))));
		}
		function FollowOverlay(props) {
			const { api, t, open } = props;
			const snap = React.useSyncExternalStore(api.subscribe, api.getSnapshot);
			const [panelOpen, setPanelOpen] = React.useState(false);
			const count = snap.questionSessions.length;
			const layer = {
				position: 'fixed', bottom: 128, left: 12, zIndex: 40,
				display: 'flex', flexDirection: 'column', gap: 8, alignItems: 'flex-start',
				pointerEvents: 'auto',
			};
			const button = {
				display: 'inline-flex', alignItems: 'center', gap: 8,
				borderRadius: 999, border: '1px solid var(--dsw-alias-border-l1)',
				background: snap.follow ? 'var(--dsw-alias-interactive-bg-hover)' : 'var(--dsw-alias-bg-base)',
				boxShadow: 'var(--dsw-shadow-lv2)', padding: '7px 12px', cursor: 'pointer',
				fontFamily: 'inherit', fontSize: 13, color: 'var(--dsw-alias-label-primary)',
			};
			const badge = {
				minWidth: 18, height: 18, borderRadius: 999, padding: '0 5px',
				background: 'var(--dsw-alias-state-business-primary)', color: '#fff',
				fontSize: 11, lineHeight: '18px', textAlign: 'center', fontWeight: 600,
			};
			const panel = {
				width: 340, maxWidth: 'calc(100vw - 24px)', maxHeight: '46vh',
				border: '1px solid var(--dsw-alias-border-l1)', borderRadius: 12,
				background: 'var(--dsw-alias-bg-base)', boxShadow: 'var(--dsw-shadow-lv2)',
				display: 'flex', flexDirection: 'column', overflow: 'hidden',
			};
			const head = {
				display: 'flex', alignItems: 'center', justifyContent: 'space-between',
				padding: '10px 12px', borderBottom: '1px solid var(--dsw-alias-border-l2)',
				fontSize: 13, fontWeight: 600, color: 'var(--dsw-alias-label-primary)',
			};
			const body = {
				padding: '6px 8px 10px', overflowY: 'auto', display: 'flex', flexDirection: 'column', gap: 6,
			};
			const hint = { fontSize: 12, color: 'var(--dsw-alias-label-tertiary)', lineHeight: '18px', padding: '0 4px' };
			const row = {
				display: 'flex', alignItems: 'center', gap: 8, padding: '8px 10px',
				borderRadius: 8, cursor: 'pointer', border: '1px solid transparent',
				background: 'var(--dsw-alias-bg-layer-1)', fontSize: 12,
				color: 'var(--dsw-alias-label-primary)',
			};
			const meta = { marginLeft: 'auto', color: 'var(--dsw-alias-label-tertiary)', fontSize: 11, whiteSpace: 'nowrap' };
			return React.createElement('div', { style: layer }, React.createElement('button', { type: 'button', style: button, onClick: () => setPanelOpen((v) => !v) }, React.createElement('span', null, t('label')), count > 0 ? React.createElement('span', { style: badge }, String(count)) : null, snap.follow ? React.createElement('span', { style: { fontSize: 11, color: 'var(--dsw-alias-state-business-primary)' } }, '●') : null), panelOpen ? React.createElement('div', { style: panel }, React.createElement('div', { style: head }, React.createElement('span', null, t('follow')), React.createElement('button', {
				type: 'button',
				onClick: () => void api.toggleFollow(),
				style: {
					...button, boxShadow: 'none', padding: '3px 10px', fontSize: 12,
					background: snap.follow ? 'var(--dsw-alias-state-business-primary)' : 'var(--dsw-alias-bg-layer-1)',
					color: snap.follow ? '#fff' : 'var(--dsw-alias-label-primary)',
				},
			}, snap.follow ? '开' : '关')), React.createElement('div', { style: body }, React.createElement('div', { style: hint }, t('followHint')), count === 0
				? React.createElement('div', { style: { ...hint, padding: '8px 4px' } }, t('empty'))
				: snap.questionSessions.map((id) => React.createElement('div', {
					key: id,
					style: row,
					onClick: () => open(id),
				}, React.createElement('span', null, snap.labels[id] || id.slice(0, 12) + '…'), React.createElement('span', { style: meta }, t('question')))))) : null);
		}
		return module.exports;
	}
});
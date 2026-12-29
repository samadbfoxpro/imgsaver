using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Web.WebView2.Core;
using Newtonsoft.Json.Linq;
using System.Linq;
using System.Runtime.InteropServices;

namespace imgsaver
{
    public partial class BrowserWindow
    {
        private void InjectSnippetHelperScript(WebView2 webView)
        {
            bool showMiniClipImageImportButtons = _currentSettings?.ShowMiniClipImageImportButtons == true;
            bool showQuickPasteButton = _currentSettings?.ShowQuickPasteButton == true;
            bool enableAutoQuickPaste = (_currentSettings?.EnableAutoQuickPaste == true) && !_isAutoQuickPastePaused;
            bool showAutoPastePins = _currentSettings?.ShowAutoPastePins == true;
            int targetTabNum = _currentSettings?.AutoPinTargetTabNumber ?? 0;
            if (showAutoPastePins && targetTabNum > 0)
            {
                var ownerTab = GetTabItemForCoreWebView2(webView.CoreWebView2);
                int tabIndex = ownerTab != null ? BrowserTabs.Items.IndexOf(ownerTab) : -1;
                if (tabIndex >= 0 && (tabIndex + 1) != targetTabNum)
                    showAutoPastePins = false;
            }
            int autoPastePinsOpacity = _currentSettings?.AutoPastePinsOpacity ?? 100;
            double targetInputPinX = _currentSettings?.TargetInputPinX ?? 100;
            double targetInputPinY = _currentSettings?.TargetInputPinY ?? 150;
            double targetActionPinX = _currentSettings?.TargetActionPinX ?? 100;
            double targetActionPinY = _currentSettings?.TargetActionPinY ?? 220;
            string script = BuildSnippetHelperScript(showMiniClipImageImportButtons, showQuickPasteButton, enableAutoQuickPaste, showAutoPastePins, autoPastePinsOpacity, targetInputPinX, targetInputPinY, targetActionPinX, targetActionPinY);
            webView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(script);
            webView.CoreWebView2.ExecuteScriptAsync(script);

            // BELT-AND-SUSPENDERS: AddScriptToExecuteOnDocumentCreatedAsync is documented
            // to run in all frames including iframes, but in practice we've observed it
            // NOT reaching seaart.ai's same-origin iframe (id="myIframe", src=".../comfyui/")
            // that hosts its LiteGraph/ComfyUI canvas editor -- no [IFRAME] hook log ever
            // appears for that site even after minutes of interaction, while it works fine
            // on every other site tested (Google, Facebook, etc). Rather than depend on that
            // behavior, we ALSO explicitly inject into every child frame the moment it's
            // created, using the frame-scoped CoreWebView2Frame.ExecuteScriptAsync API. This
            // doesn't rely on any "applies to all frames" assumption at all.
            if (!_frameCreatedHooked.Contains(webView.CoreWebView2))
            {
                _frameCreatedHooked.Add(webView.CoreWebView2);
                webView.CoreWebView2.FrameCreated += CoreWebView2_FrameCreated;
            }
        }

        private readonly System.Collections.Generic.HashSet<CoreWebView2> _frameCreatedHooked = new System.Collections.Generic.HashSet<CoreWebView2>();
        private long _lastQuickPasteTime = 0;

        private void CoreWebView2_FrameCreated(object? sender, CoreWebView2FrameCreatedEventArgs e)
        {
            DebugLog($"[C#] FrameCreated: Name='{e.Frame.Name}'");

            e.Frame.NavigationStarting += (s3, e3) =>
            {
                DebugLog($"[C#] Frame NavigationStarting: Uri='{e3.Uri}'");
            };

            // 1) Inject immediately in case DOM is already loaded
            _ = InjectIntoFrameAsync(e.Frame);

            // 2) Inject on DOMContentLoaded for subsequent page loads
            e.Frame.DOMContentLoaded += async (s2, e2) =>
            {
                await InjectIntoFrameAsync(e.Frame);
            };
        }

        private async System.Threading.Tasks.Task InjectIntoFrameAsync(CoreWebView2Frame frame)
        {
            try
            {
                bool showMiniClip = _currentSettings?.ShowMiniClipImageImportButtons == true;
                bool showQuickPaste = _currentSettings?.ShowQuickPasteButton == true;
                bool enableAutoQuickPaste = (_currentSettings?.EnableAutoQuickPaste == true) && !_isAutoQuickPastePaused;
                bool showAutoPastePins = _currentSettings?.ShowAutoPastePins == true;
                int targetTabNum = _currentSettings?.AutoPinTargetTabNumber ?? 0;
                if (showAutoPastePins && targetTabNum > 0 && BrowserTabs.SelectedIndex >= 0 && (BrowserTabs.SelectedIndex + 1) != targetTabNum)
                    showAutoPastePins = false;
                int autoPastePinsOpacity = _currentSettings?.AutoPastePinsOpacity ?? 100;
                double targetInputPinX = _currentSettings?.TargetInputPinX ?? 100;
                double targetInputPinY = _currentSettings?.TargetInputPinY ?? 150;
                double targetActionPinX = _currentSettings?.TargetActionPinX ?? 100;
                double targetActionPinY = _currentSettings?.TargetActionPinY ?? 220;
                string script = BuildSnippetHelperScript(showMiniClip, showQuickPaste, enableAutoQuickPaste, showAutoPastePins, autoPastePinsOpacity, targetInputPinX, targetInputPinY, targetActionPinX, targetActionPinY);
                string result = await frame.ExecuteScriptAsync(script);
                DebugLog($"[C#] Injected Quick Paste script into frame '{frame.Name}', ExecuteScriptAsync result='{result}'");
            }
            catch (Exception ex)
            {
                DebugLog($"[C#] EXCEPTION injecting into frame '{frame.Name}': " + ex.Message);
            }
        }

        private string BuildSnippetHelperScript(bool showMiniClipImageImportButtons, bool showQuickPasteButton, bool enableAutoQuickPaste, bool showAutoPastePins, int autoPastePinsOpacity, double targetInputPinX, double targetInputPinY, double targetActionPinX, double targetActionPinY)
        {
            string script = @"
                (function() {
                  try {
                    function dbg(msg) {}

                    // DIAGNOSTIC CROSS-FRAME MESSAGE FORWARDER WITH RECURSIVE BUBBLING
                    window.addEventListener('message', (e) => {
                        if (!e.data) return;
                        if (window === window.top) {
                            if (e.data.type === 'imgsaver_dbg') {
                                dbg('[Frame Log] ' + e.data.msg);
                            }
                            if (e.data.type === 'imgsaver_keyup') {
                                if (window.chrome && window.chrome.webview) {
                                    window.chrome.webview.postMessage({ type: 'keyup', key: e.data.key });
                                }
                            }
                            if (e.data.type === 'imgsaver_diag_event') {
                                if (window.chrome && window.chrome.webview) {
                                    window.chrome.webview.postMessage(e.data);
                                }
                            }
                            if (e.data.type === 'imgsaver_quick_paste_click') {
                                dbg('[Frame Log] Forwarding quick_paste_click from frame');
                                if (window.chrome && window.chrome.webview) {
                                    window.chrome.webview.postMessage({
                                        type: 'quick_paste_click',
                                        x: e.data.x,
                                        y: e.data.y
                                    });
                                }
                            }
                        } else {
                            if (['imgsaver_dbg', 'imgsaver_keyup', 'imgsaver_quick_paste_click', 'imgsaver_diag_event'].includes(e.data.type)) {
                                try {
                                    window.parent.postMessage(e.data, '*');
                                } catch (err) {}
                            }
                        }
                    });

                    // Diagnostic client-side error and CSP monitoring
                    if (!window.__imgsaver_diag_hooked) {
                        window.__imgsaver_diag_hooked = true;
                        function sendDiag(cat, lvl, msg, det) {
                            try {
                                var payload = { type: 'imgsaver_diag_event', category: cat, level: lvl, message: msg, details: det || '' };
                                if (window === window.top && window.chrome && window.chrome.webview) {
                                    window.chrome.webview.postMessage(payload);
                                } else {
                                    window.parent.postMessage(payload, '*');
                                }
                            } catch(err) {}
                        }

                        window.addEventListener('error', function(ev) {
                            var loc = ev.filename ? (ev.filename + ':' + ev.lineno + ':' + ev.colno) : 'inline';
                            var stk = ev.error && ev.error.stack ? '\n' + ev.error.stack : '';
                            sendDiag('JS_ERR', 'ERROR', ev.message || 'Script error', 'Location=' + loc + stk);
                        }, true);

                        window.addEventListener('unhandledrejection', function(ev) {
                            var r = ev.reason ? (ev.reason.stack || ev.reason.message || String(ev.reason)) : 'Unhandled rejection';
                            sendDiag('JS_ERR', 'PROMISE_REJECT', r, 'URL=' + window.location.href);
                        });

                        window.addEventListener('securitypolicyviolation', function(ev) {
                            sendDiag('SECURITY', 'CSP_VIOLATION', 'Directive=' + ev.violatedDirective + ' Blocked=' + ev.blockedURI, 'Policy=' + ev.originalPolicy);
                        });
                    }

                    // 100% Page & Script Load Completion Monitor
                    try {
                        const notify100Percent = () => {
                            if (document.readyState === 'complete') {
                                if (window === window.top && window.chrome && window.chrome.webview) {
                                    window.chrome.webview.postMessage({ type: 'pageFullyLoaded', url: window.location.href });
                                }
                            }
                        };
                        if (document.readyState === 'complete') {
                            setTimeout(notify100Percent, 200);
                        } else {
                            window.addEventListener('load', () => setTimeout(notify100Percent, 200));
                            document.addEventListener('readystatechange', notify100Percent);
                        }
                    } catch (e) {}

                    const imgsaverShowMiniClipImageImportButtons = __SHOW_MINI_CLIP_IMAGE_IMPORT_BUTTONS__;
                    window.imgsaver_insertSnippet = function(text, keyLength) {
                        const getActive = (el = document.activeElement) => 
                            el && el.shadowRoot && el.shadowRoot.activeElement ? getActive(el.shadowRoot.activeElement) : el;
                        const target = getActive();
                        if (!target) return;
                        if (target.tagName === 'INPUT' || target.tagName === 'TEXTAREA') {
                            const start = target.selectionStart;
                            target.setSelectionRange(start - keyLength, start);
                            let ok = false;
                            try { ok = document.execCommand('insertText', false, text); } catch(e) {}
                            if (!ok) {
                                const val = target.value;
                                const newVal = val.slice(0, start - keyLength) + text + val.slice(start);
                                const prototype = target.tagName === 'TEXTAREA' ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
                                const desc = Object.getOwnPropertyDescriptor(prototype, 'value');
                                if (desc && desc.set) { desc.set.call(target, newVal); } else { target.value = newVal; }
                                const newPos = start - keyLength + text.length;
                                target.setSelectionRange(newPos, newPos);
                            }
                            ['input', 'change'].forEach(ev => target.dispatchEvent(new Event(ev, { bubbles: true })));
                        } else if (target.isContentEditable) {
                            for(let i=0; i<keyLength; i++) { document.execCommand('delete', false, null); }
                            document.execCommand('insertText', false, text);
                        }
                    };
                    if (!window.imgsaver_hooked) {
                        window.addEventListener('keyup', e => {
                            if (e.key.length === 1 || e.key === 'Backspace' || e.key === 'Enter' || e.key === 'Tab' || e.key === 'Escape' || e.key === ' ') {
                                if (window === window.top) {
                                    if (window.chrome && window.chrome.webview) {
                                        window.chrome.webview.postMessage({ type: 'keyup', key: e.key });
                                    }
                                } else {
                                    try {
                                        window.parent.postMessage({ type: 'imgsaver_keyup', key: e.key }, '*');
                                    } catch (err) {}
                                }
                            }
                        }, true);
                        window.imgsaver_hooked = true;
                    }
                    // --- Quick Paste Helper Button Feature ---
                    // NOTE: moved above the Mini Clip early-return below, so this feature keeps
                    // working even when ShowMiniClipImageImportButtons is disabled.
                    if (!window.imgsaver_quickPasteHooked) {
                        (function() {
                            if (!__SHOW_QUICK_PASTE_BUTTON__) return;
                            dbg('Quick Paste script hooked on (' + location.href + (window !== window.top ? ' [IFRAME]' : ' [TOP]') + ')');
                            let activeInput = null;
                            let button = null;
                            let lastPasteTime = 0;

                            function createButton() {
                                if (button) return;
                                button = document.createElement('div');
                                button.innerText = '📋 BR Paste';
                                button.style.position = 'absolute';
                                button.style.zIndex = '999999999';
                                button.style.background = '#222226';
                                button.style.border = '1px solid #FF9800';
                                button.style.color = '#F5F5F5';
                                button.style.fontWeight = 'bold';
                                button.style.fontSize = '14px';
                                button.style.padding = '9px 18px';
                                button.style.borderRadius = '24px';
                                button.style.boxShadow = '0 5px 15px rgba(0,0,0,0.5)';
                                button.style.cursor = 'pointer';
                                button.style.opacity = '0.9';
                                button.style.transition = 'opacity 0.2s, background-color 0.2s, border-color 0.2s';
                                button.style.userSelect = 'none';
                                button.style.pointerEvents = 'auto';

                                button.addEventListener('mouseenter', () => {
                                    button.style.opacity = '1.0';
                                    button.style.backgroundColor = '#2c2c32';
                                    button.style.borderColor = '#FFA726';
                                });
                                button.addEventListener('mouseleave', () => {
                                    button.style.opacity = '0.9';
                                    button.style.backgroundColor = '#222226';
                                    button.style.borderColor = '#FF9800';
                                });

                                document.body.appendChild(button);
                            }

                            // Walks up through same-origin iframes to turn a rect that's
                            // local to THIS document into one relative to the top-level
                            // WebView2 document. seaart.ai's canvas editor lives inside a
                            // same-origin iframe (myIframe -> /comfyui/), so window.frameElement
                            // is accessible here and lets us add up the offsets.
                            function getAbsoluteRect(el) {
                                let rect = el.getBoundingClientRect();
                                let x = rect.left, y = rect.top, w = rect.width, h = rect.height;
                                let win = window;
                                while (win !== win.top) {
                                    let frameEl;
                                    try { frameEl = win.frameElement; } catch (err) { break; }
                                    if (!frameEl) break;
                                    const fr = frameEl.getBoundingClientRect();
                                    x += fr.left;
                                    y += fr.top;
                                    win = win.parent;
                                }
                                return { x, y, w, h };
                            }

                            window.imgsaver_blockContextMenu = false;

                            const preventBlur = (e) => {
                                if (!button || (e.target !== button && !button.contains(e.target))) return;
                                e.preventDefault();
                                e.stopImmediatePropagation();
                            };

                            const triggerPaste = (e) => {
                                if (!button || (e.target !== button && !button.contains(e.target))) return;
                                e.preventDefault();
                                e.stopImmediatePropagation();

                                if (!activeInput) return;

                                const now = Date.now();
                                if (now - lastPasteTime < 500) {
                                    return; // Avoid duplicate paste from pointerup + mouseup + touchend
                                }
                                lastPasteTime = now;

                                // Temporarily block all context menus globally for 600ms
                                window.imgsaver_blockContextMenu = true;
                                setTimeout(() => {
                                    window.imgsaver_blockContextMenu = false;
                                }, 600);

                                // Ensure activeInput is immediately focused and selected in DOM as well
                                try {
                                    activeInput.focus({ preventScroll: true });
                                    if (typeof activeInput.select === 'function') {
                                        activeInput.select();
                                    }
                                } catch(focusErr) {}

                                const r = getAbsoluteRect(activeInput);
                                const clickX = r.x + r.w / 2;
                                const clickY = r.y + r.h / 2;
                                dbg('BR Paste pressed. Sending physical click at rect=' + JSON.stringify(r));
                                if (window === window.top) {
                                    if (window.chrome && window.chrome.webview) {
                                        window.chrome.webview.postMessage({
                                            type: 'quick_paste_click',
                                            x: clickX,
                                            y: clickY
                                        });
                                    }
                                } else {
                                    try {
                                        window.parent.postMessage({
                                            type: 'imgsaver_quick_paste_click',
                                            x: r.x + r.w / 2,
                                            y: r.y + r.h / 2
                                        }, '*');
                                    } catch (err) {
                                        dbg('Error sending message to parent window: ' + err.message);
                                    }
                                }
                            };

                            ['mousedown', 'pointerdown', 'touchstart'].forEach(evName => {
                                document.addEventListener(evName, preventBlur, true);
                            });

                            ['mouseup', 'pointerup', 'touchend'].forEach(evName => {
                                document.addEventListener(evName, triggerPaste, true);
                            });

                            document.addEventListener('contextmenu', (e) => {
                                if (window.imgsaver_blockContextMenu) {
                                    e.preventDefault();
                                    e.stopImmediatePropagation();
                                    return;
                                }
                                if (button && (e.target === button || button.contains(e.target))) {
                                    e.preventDefault();
                                    e.stopImmediatePropagation();
                                }
                            }, true);

                            function positionButton(el) {
                                if (!button) createButton();
                                button.style.display = 'block';

                                const rect = el.getBoundingClientRect();
                                const scrollTop = window.pageYOffset || document.documentElement.scrollTop;
                                const scrollLeft = window.pageXOffset || document.documentElement.scrollLeft;

                                const btnHeight = 38;
                                const top = rect.top + scrollTop - btnHeight - 12;
                                const left = rect.left + scrollLeft + (rect.width - 120) / 2;

                                const maxLeft = Math.max(8, (window.innerWidth || document.documentElement.clientWidth || 800) - 130);
                                const clampedLeft = Math.max(8, Math.min(maxLeft, left));

                                button.style.top = `${top >= 0 ? top : rect.bottom + scrollTop + 12}px`;
                                button.style.left = `${clampedLeft}px`;
                            }

                            function hideButton() {
                                if (button) {
                                    button.style.display = 'none';
                                }
                            }

                            document.addEventListener('focusin', (e) => {
                                let el = e.target;
                                if (el && (el.tagName === 'INPUT' || el.tagName === 'TEXTAREA' || el.isContentEditable)) {
                                    if (el.tagName === 'INPUT' && ['checkbox', 'radio', 'file', 'submit', 'button', 'image', 'hidden'].includes(el.type)) {
                                        return;
                                    }
                                    dbg('focusin on ' + el.tagName + '.' + el.className);
                                    activeInput = el;
                                    setTimeout(() => {
                                        if (activeInput === el) positionButton(el);
                                    }, 80);
                                }
                            }, true); // capture: run before any capturing listener the page itself
                                      // might use to stop propagation before it reaches us in bubble phase

                            document.addEventListener('focusout', (e) => {
                                setTimeout(() => {
                                    if (document.activeElement !== activeInput) {
                                        hideButton();
                                        activeInput = null;
                                    }
                                }, 250);
                            }, true);

                            // DIAGNOSTIC: log the first couple of clicks in this document no
                            // matter what they hit, so we can tell whether ANY of our listeners
                            // are even reachable in this frame at all (independent of focusin).
                            let __imgsaverClickDbgCount = 0;
                            document.addEventListener('click', (e) => {
                                if (__imgsaverClickDbgCount++ < 5) {
                                    dbg('click seen on ' + (e.target && e.target.tagName) + '.' + (e.target && e.target.className));
                                }
                            }, true);

                            window.addEventListener('resize', () => {
                                if (activeInput) positionButton(activeInput);
                            });
                            window.addEventListener('scroll', () => {
                                if (activeInput) positionButton(activeInput);
                            }, true);

                            window.imgsaver_insertQuickPasteText = function(text) {
                                let el = document.activeElement || activeInput;
                                if (el) {
                                    if (el.tagName === 'INPUT' || el.tagName === 'TEXTAREA') {
                                        const prototype = el.tagName === 'TEXTAREA' ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
                                        const desc = Object.getOwnPropertyDescriptor(prototype, 'value');
                                        if (desc && desc.set) { desc.set.call(el, text); } else { el.value = text; }
                                        el.setSelectionRange(text.length, text.length);
                                        ['input', 'change'].forEach(ev => el.dispatchEvent(new Event(ev, { bubbles: true })));
                                    } else if (el.isContentEditable) {
                                        el.innerText = text;
                                        el.dispatchEvent(new Event('input', { bubbles: true }));
                                    }
                                }
                            };
                        })();
                        window.imgsaver_quickPasteHooked = true;
                    }

                    // --- Draggable Visual Target Action & Input Pins (Auto Quick Paste Target Pins) ---
                    if (window === window.top) {
                        (function() {
                            const showPins = __SHOW_AUTO_PASTE_PINS__;
                            const existingPin1 = document.getElementById('imgsaver_pin_input');
                            const existingPin2 = document.getElementById('imgsaver_pin_action');
                            if (!showPins) {
                                if (existingPin1) existingPin1.remove();
                                if (existingPin2) existingPin2.remove();
                                return;
                            }

                            // Ensure pins are never completely invisible (minimum 0.25 opacity)
                            const rawOpacity = (__AUTO_PASTE_PINS_OPACITY__ / 100);
                            const targetOpacity = Math.max(0.25, Math.min(1.0, isNaN(rawOpacity) ? 1.0 : rawOpacity)).toFixed(2);

                            const PIN_SIZE = 38;
                            const PADDING = 10;

                            function getSafeCoord(x, y, fallbackX, fallbackY) {
                                const winW = window.innerWidth || document.documentElement.clientWidth || 800;
                                const winH = window.innerHeight || document.documentElement.clientHeight || 600;
                                const maxW = Math.max(PADDING, winW - PIN_SIZE - PADDING);
                                const maxH = Math.max(PADDING, winH - PIN_SIZE - PADDING);
                                let safeX = (typeof x === 'number' && !isNaN(x) && x >= 0) ? x : fallbackX;
                                let safeY = (typeof y === 'number' && !isNaN(y) && y >= 0) ? y : fallbackY;
                                safeX = Math.max(PADDING, Math.min(maxW, safeX));
                                safeY = Math.max(PADDING, Math.min(maxH, safeY));
                                return { x: safeX, y: safeY };
                            }

                            function createPin(id, label, initialX, initialY, fallbackX, fallbackY, bgColor, tooltip, onSavePos) {
                                let safePos = getSafeCoord(initialX, initialY, fallbackX, fallbackY);

                                let pin = document.getElementById(id);
                                if (pin) {
                                    pin.style.setProperty('left', safePos.x + 'px', 'important');
                                    pin.style.setProperty('top', safePos.y + 'px', 'important');
                                    pin.style.setProperty('opacity', targetOpacity, 'important');
                                    pin.style.setProperty('display', 'flex', 'important');
                                    if (!pin.isConnected || pin.parentElement !== (document.documentElement || document.body)) {
                                        (document.documentElement || document.body).appendChild(pin);
                                    }
                                    return pin;
                                }

                                pin = document.createElement('div');
                                pin.id = id;
                                pin.setAttribute('title', tooltip + ' (دابل کلیک برای بازگشت به موقعیت پیش‌فرض)');
                                pin.style.setProperty('position', 'fixed', 'important');
                                pin.style.setProperty('left', safePos.x + 'px', 'important');
                                pin.style.setProperty('top', safePos.y + 'px', 'important');
                                pin.style.setProperty('width', PIN_SIZE + 'px', 'important');
                                pin.style.setProperty('height', PIN_SIZE + 'px', 'important');
                                pin.style.setProperty('border-radius', '50%', 'important');
                                pin.style.setProperty('background', bgColor, 'important');
                                pin.style.setProperty('color', '#FFFFFF', 'important');
                                pin.style.setProperty('font-weight', 'bold', 'important');
                                pin.style.setProperty('font-size', '16px', 'important');
                                pin.style.setProperty('display', 'flex', 'important');
                                pin.style.setProperty('align-items', 'center', 'important');
                                pin.style.setProperty('justify-content', 'center', 'important');
                                pin.style.setProperty('box-shadow', '0 6px 20px rgba(0,0,0,0.7), 0 0 0 2.5px rgba(255,255,255,0.9)', 'important');
                                pin.style.setProperty('cursor', 'grab', 'important');
                                pin.style.setProperty('z-index', '2147483647', 'important');
                                pin.style.setProperty('user-select', 'none', 'important');
                                pin.style.setProperty('touch-action', 'none', 'important');
                                pin.style.setProperty('opacity', targetOpacity, 'important');
                                pin.style.setProperty('transition', 'transform 0.1s, box-shadow 0.1s, opacity 0.2s', 'important');
                                pin.style.setProperty('pointer-events', 'auto', 'important');
                                pin.innerText = label;

                                let isDragging = false;
                                let startX = 0, startY = 0;
                                let startLeft = 0, startTop = 0;

                                pin.addEventListener('pointerdown', (e) => {
                                    isDragging = true;
                                    pin.style.setProperty('cursor', 'grabbing', 'important');
                                    pin.style.setProperty('transform', 'scale(1.22)', 'important');
                                    pin.style.setProperty('opacity', '1.0', 'important');
                                    try { pin.setPointerCapture(e.pointerId); } catch(err){}
                                    startX = e.clientX;
                                    startY = e.clientY;
                                    startLeft = parseFloat(pin.style.left) || safePos.x;
                                    startTop = parseFloat(pin.style.top) || safePos.y;
                                    e.preventDefault();
                                    e.stopPropagation();
                                }, true);

                                pin.addEventListener('pointermove', (e) => {
                                    if (!isDragging) return;
                                    const dx = e.clientX - startX;
                                    const dy = e.clientY - startY;
                                    const winW = window.innerWidth || document.documentElement.clientWidth || 800;
                                    const winH = window.innerHeight || document.documentElement.clientHeight || 600;
                                    const maxW = Math.max(PADDING, winW - PIN_SIZE - PADDING);
                                    const maxH = Math.max(PADDING, winH - PIN_SIZE - PADDING);
                                    let newLeft = Math.max(PADDING, Math.min(maxW, startLeft + dx));
                                    let newTop = Math.max(PADDING, Math.min(maxH, startTop + dy));
                                    pin.style.setProperty('left', newLeft + 'px', 'important');
                                    pin.style.setProperty('top', newTop + 'px', 'important');
                                    e.preventDefault();
                                    e.stopPropagation();
                                }, true);

                                const endDrag = (e) => {
                                    if (!isDragging) return;
                                    isDragging = false;
                                    pin.style.setProperty('cursor', 'grab', 'important');
                                    pin.style.setProperty('transform', 'scale(1)', 'important');
                                    pin.style.setProperty('opacity', targetOpacity, 'important');
                                    try { pin.releasePointerCapture(e.pointerId); } catch(err){}
                                    const curX = parseFloat(pin.style.left) || safePos.x;
                                    const curY = parseFloat(pin.style.top) || safePos.y;
                                    onSavePos(curX, curY);
                                    e.preventDefault();
                                    e.stopPropagation();
                                };

                                pin.addEventListener('pointerup', endDrag, true);
                                pin.addEventListener('pointercancel', endDrag, true);

                                // Double-click resets pin directly back to default safe coordinates
                                pin.addEventListener('dblclick', (e) => {
                                    e.preventDefault();
                                    e.stopPropagation();
                                    const safe = getSafeCoord(fallbackX, fallbackY, fallbackX, fallbackY);
                                    pin.style.setProperty('left', safe.x + 'px', 'important');
                                    pin.style.setProperty('top', safe.y + 'px', 'important');
                                    onSavePos(safe.x, safe.y);
                                }, true);

                                (document.documentElement || document.body).appendChild(pin);
                                return pin;
                            }

                            const pin1 = createPin('imgsaver_pin_input', '①', __TARGET_INPUT_PIN_X__, __TARGET_INPUT_PIN_Y__, 80, 120, 'linear-gradient(135deg, #3B82F6, #1D4ED8)', 'پین ۱: محل فیلد ورودی متن', (x, y) => {
                                if (window.chrome && window.chrome.webview) {
                                    window.chrome.webview.postMessage({
                                        type: 'update_target_pin',
                                        pin: 'input',
                                        x: x,
                                        y: y
                                    });
                                }
                            });

                            const pin2 = createPin('imgsaver_pin_action', '②', __TARGET_ACTION_PIN_X__, __TARGET_ACTION_PIN_Y__, 80, 180, 'linear-gradient(135deg, #10B981, #059669)', 'پین ۲: محل دکمه اقدام نهایی', (x, y) => {
                                if (window.chrome && window.chrome.webview) {
                                    window.chrome.webview.postMessage({
                                        type: 'update_target_pin',
                                        pin: 'action',
                                        x: x,
                                        y: y
                                    });
                                }
                            });

                            // Enforces that pins NEVER leave the viewport on resize or resolution change
                            function enforceViewportClamp() {
                                [
                                    { id: 'imgsaver_pin_input', fallbackX: 80, fallbackY: 120, name: 'input' },
                                    { id: 'imgsaver_pin_action', fallbackX: 80, fallbackY: 180, name: 'action' }
                                ].forEach(item => {
                                    const p = document.getElementById(item.id);
                                    if (!p) return;
                                    if (!p.isConnected) {
                                        (document.documentElement || document.body).appendChild(p);
                                    }
                                    const curX = parseFloat(p.style.left) || item.fallbackX;
                                    const curY = parseFloat(p.style.top) || item.fallbackY;
                                    const safe = getSafeCoord(curX, curY, item.fallbackX, item.fallbackY);
                                    if (Math.abs(curX - safe.x) > 1 || Math.abs(curY - safe.y) > 1) {
                                        p.style.setProperty('left', safe.x + 'px', 'important');
                                        p.style.setProperty('top', safe.y + 'px', 'important');
                                        if (window.chrome && window.chrome.webview) {
                                            window.chrome.webview.postMessage({
                                                type: 'update_target_pin',
                                                pin: item.name,
                                                x: safe.x,
                                                y: safe.y
                                            });
                                        }
                                    }
                                });
                            }

                            window.addEventListener('resize', enforceViewportClamp, { passive: true });

                            // Periodically ensure pins remain attached and clamped even across SPA re-renders
                            const pinWatcher = setInterval(() => {
                                if (!showPins) {
                                    clearInterval(pinWatcher);
                                    return;
                                }
                                enforceViewportClamp();
                            }, 1500);
                        })();
                    }

                    window.imgsaver_miniClipEnabled = imgsaverShowMiniClipImageImportButtons;
                    if (!imgsaverShowMiniClipImageImportButtons) {
                        document.querySelectorAll('[data-imgsaver-mini-clip-import-button=""true""]').forEach(btn => btn.remove());
                        if (window.imgsaver_miniClipButtonsMap) window.imgsaver_miniClipButtonsMap.clear();
                        return;
                    }
                    if (!window.imgsaver_miniClipImageButtonsHooked) {
                        const MIN_IMAGE_SIZE = 360;
                        const MIN_VISIBLE_SIZE = 80;
                        const BUTTON_WIDTH = 32;
                        const BUTTON_HEIGHT = 32;
                        // img -> { btn, onEnter, onLeave }
                        const buttons = window.imgsaver_miniClipButtonsMap = new Map();
                        let hideTimer = null;

                        // Touch screens (and hybrid touch/mouse Windows devices) have no hover state,
                        // so the button can't rely on mouseenter/mouseleave to become visible/tappable.
                        const isCoarsePointer = () => {
                            try {
                                return (window.matchMedia && window.matchMedia('(any-pointer: coarse)').matches) ||
                                    navigator.maxTouchPoints > 0 ||
                                    'ontouchstart' in window;
                            } catch (e) { return false; }
                        };

                        const importIconSvg = '<svg width=""16"" height=""16"" viewBox=""0 0 24 24"" fill=""none"" xmlns=""http://www.w3.org/2000/svg"" style=""flex:none""><path d=""M12 3v10.5"" stroke=""currentColor"" stroke-width=""2.2"" stroke-linecap=""round""/><path d=""M7.5 10.5 12 15l4.5-4.5"" stroke=""currentColor"" stroke-width=""2.2"" stroke-linecap=""round"" stroke-linejoin=""round""/><path d=""M4.5 17.5v1.8c0 .94.76 1.7 1.7 1.7h11.6c.94 0 1.7-.76 1.7-1.7v-1.8"" stroke=""currentColor"" stroke-width=""2.2"" stroke-linecap=""round"" stroke-linejoin=""round""/></svg>';

                        const isElementSane = el => {
                            const style = getComputedStyle(el);
                            return style.visibility !== 'hidden' && style.display !== 'none' && parseFloat(style.opacity || '1') > 0.05;
                        };

                        const canImport = img => {
                            if (!window.imgsaver_miniClipEnabled) return false;
                            if (!img || !img.isConnected || !img.src) return false;
                            if (img.closest('[data-imgsaver-mini-clip-import-button]')) return false;
                            if (img.getAttribute('aria-hidden') === 'true' || img.getAttribute('role') === 'presentation') return false;
                            const src = img.currentSrc || img.src || '';
                            if (!/^(https?:|blob:|data:image\/)/i.test(src)) return false;
                            const naturalWidth = img.naturalWidth || 0;
                            const naturalHeight = img.naturalHeight || 0;
                            if (naturalWidth && naturalHeight && (naturalWidth < MIN_IMAGE_SIZE || naturalHeight < MIN_IMAGE_SIZE)) return false;
                            const rect = img.getBoundingClientRect();
                            if (rect.width < 90 || rect.height < 90) return false;
                            if (!isElementSane(img)) return false;
                            let parent = img.parentElement;
                            let depth = 0;
                            while (parent && depth < 6) {
                                if (!isElementSane(parent)) return false;
                                parent = parent.parentElement;
                                depth++;
                            }
                            return rect.bottom > 0 && rect.right > 0 && rect.top < innerHeight && rect.left < innerWidth;
                        };

                        // Intersect the image's box with every scroll-clipping ancestor so the
                        // button is only ever placed over the part of the image that is actually visible.
                        const getVisibleRect = img => {
                            const r = img.getBoundingClientRect();
                            let left = r.left, top = r.top, right = r.right, bottom = r.bottom;
                            let parent = img.parentElement;
                            let depth = 0;
                            while (parent && parent !== document.documentElement && depth < 12) {
                                const cs = getComputedStyle(parent);
                                if (/(hidden|auto|scroll|clip)/.test(cs.overflowX + cs.overflowY)) {
                                    const pr = parent.getBoundingClientRect();
                                    left = Math.max(left, pr.left);
                                    top = Math.max(top, pr.top);
                                    right = Math.min(right, pr.right);
                                    bottom = Math.min(bottom, pr.bottom);
                                }
                                parent = parent.parentElement;
                                depth++;
                            }
                            left = Math.max(left, 0);
                            top = Math.max(top, 0);
                            right = Math.min(right, innerWidth);
                            bottom = Math.min(bottom, innerHeight);
                            return { left, top, right, bottom, width: right - left, height: bottom - top };
                        };

                        const postImport = img => {
                            const uri = img.currentSrc || img.src;
                            if (uri && window.chrome && window.chrome.webview) {
                                window.chrome.webview.postMessage({ type: 'miniClipImageImport', uri });
                            }
                        };

                        const reveal = btn => {
                            clearTimeout(btn._hideT);
                            btn.style.opacity = '1';
                            btn.style.transform = 'scale(1) translateY(0)';
                        };
                        const conceal = btn => {
                            // No hover state exists on touch, so hiding the button would make it
                            // impossible to tap. Keep it resting in its visible state instead.
                            if (isCoarsePointer()) { reveal(btn); return; }
                            clearTimeout(btn._hideT);
                            btn._hideT = setTimeout(() => {
                                btn.style.opacity = '0';
                                btn.style.transform = 'scale(.92) translateY(2px)';
                            }, 160);
                        };

                        const createButton = img => {
                            const btn = document.createElement('button');
                            btn.type = 'button';
                            btn.dataset.imgsaverMiniClipImportButton = 'true';
                            btn.title = 'Import to Mini Clip';
                            btn.setAttribute('aria-label', 'Import to Mini Clip');
                            btn.innerHTML = importIconSvg;
                            const coarse = isCoarsePointer();
                            btn.style.cssText = [
                                'position:fixed',
                                'z-index:2147483647',
                                'width:' + BUTTON_WIDTH + 'px',
                                'height:' + BUTTON_HEIGHT + 'px',
                                'border-radius:999px',
                                'border:1px solid rgba(255,205,30,.55)',
                                'background:linear-gradient(150deg, rgba(32,30,20,.92), rgba(10,10,10,.86))',
                                'color:#ffd21f',
                                'display:flex',
                                'align-items:center',
                                'justify-content:center',
                                'gap:0',
                                'box-shadow:0 6px 18px rgba(0,0,0,.35), 0 0 0 1px rgba(0,0,0,.2) inset',
                                'backdrop-filter:blur(7px)',
                                'opacity:' + (coarse ? '.92' : '0'),
                                'cursor:pointer',
                                'touch-action:manipulation',
                                'padding:0',
                                'user-select:none',
                                'transform:' + (coarse ? 'scale(1) translateY(0)' : 'scale(.92) translateY(2px)'),
                                'transform-origin:center',
                                'transition:opacity .16s ease,transform .16s ease,box-shadow .16s ease,border-color .16s ease',
                                'pointer-events:auto'
                            ].join(';');
                            btn.addEventListener('mouseenter', () => {
                                reveal(btn);
                                btn.style.borderColor = 'rgba(255,210,31,.95)';
                                btn.style.boxShadow = '0 8px 22px rgba(0,0,0,.4), 0 0 0 1px rgba(255,210,31,.15) inset';
                            }, true);
                            btn.addEventListener('mouseleave', () => {
                                btn.style.borderColor = 'rgba(255,205,30,.55)';
                                btn.style.boxShadow = '0 6px 18px rgba(0,0,0,.35), 0 0 0 1px rgba(0,0,0,.2) inset';
                                conceal(btn);
                            }, true);
                            btn.addEventListener('pointerdown', e => {
                                e.preventDefault();
                                e.stopPropagation();
                                btn.style.transform = 'scale(.93) translateY(0)';
                            }, true);
                            btn.addEventListener('pointerup', e => {
                                e.preventDefault();
                                e.stopPropagation();
                                btn.style.transform = 'scale(1) translateY(0)';
                                postImport(img);
                            }, true);
                            btn.addEventListener('click', e => {
                                e.preventDefault();
                                e.stopPropagation();
                            }, true);
                            document.documentElement.appendChild(btn);

                            const onEnter = () => reveal(btn);
                            const onLeave = () => conceal(btn);
                            img.addEventListener('mouseenter', onEnter, true);
                            img.addEventListener('mouseleave', onLeave, true);

                            buttons.set(img, { btn, onEnter, onLeave });
                            return btn;
                        };

                        const removeEntry = (img, entry) => {
                            img.removeEventListener('mouseenter', entry.onEnter, true);
                            img.removeEventListener('mouseleave', entry.onLeave, true);
                            const btn = entry.btn;
                            clearTimeout(btn._hideT);
                            btn.style.transition = 'opacity .14s ease, transform .14s ease';
                            btn.style.opacity = '0';
                            btn.style.transform = 'scale(.8) translateY(4px)';
                            btn.style.pointerEvents = 'none';
                            setTimeout(() => btn.remove(), 160);
                            buttons.delete(img);
                        };

                        // Verifies the image is actually the top-most thing at the button's anchor
                        // point, so the button never floats over an unrelated overlay/header.
                        const isAnchorPointClear = (img, btn, x, y) => {
                            const prevDisplay = btn.style.display;
                            btn.style.display = 'none';
                            const topEl = document.elementFromPoint(x, y);
                            btn.style.display = prevDisplay;
                            if (!topEl) return false;
                            return topEl === img || img.contains(topEl) || topEl.contains(img);
                        };

                        const positionButtons = () => {
                            // Clean up buttons whose image was removed/replaced from the DOM.
                            buttons.forEach((entry, img) => {
                                if (!img.isConnected) removeEntry(img, entry);
                            });

                            document.querySelectorAll('img').forEach(img => {
                                const entry = buttons.get(img);
                                if (!canImport(img)) {
                                    if (entry) entry.btn.style.display = 'none';
                                    return;
                                }

                                const btn = entry ? entry.btn : createButton(img);
                                const visible = getVisibleRect(img);
                                if (visible.width < MIN_VISIBLE_SIZE || visible.height < MIN_VISIBLE_SIZE) {
                                    btn.style.display = 'none';
                                    return;
                                }

                                let left = visible.left + visible.width / 2 - BUTTON_WIDTH / 2;
                                let top = visible.top + visible.height / 2 - BUTTON_HEIGHT / 2;
                                left = Math.max(visible.left + 4, Math.min(left, visible.right - BUTTON_WIDTH - 4));
                                top = Math.max(visible.top + 4, Math.min(top, visible.bottom - BUTTON_HEIGHT - 4));

                                if (!isAnchorPointClear(img, btn, left + BUTTON_WIDTH / 2, top + BUTTON_HEIGHT / 2)) {
                                    btn.style.display = 'none';
                                    return;
                                }

                                btn.style.display = 'flex';
                                btn.style.left = left + 'px';
                                btn.style.top = top + 'px';
                            });
                        };

                        let raf = 0;
                        const schedule = () => {
                            if (raf) return;
                            raf = requestAnimationFrame(() => {
                                raf = 0;
                                positionButtons();
                            });
                        };

                        window.addEventListener('scroll', schedule, true);
                        window.addEventListener('resize', schedule, true);
                        document.addEventListener('load', e => {
                            if (e.target && e.target.tagName === 'IMG') schedule();
                        }, true);

                        const observer = new MutationObserver(schedule);
                        observer.observe(document.documentElement, { childList: true, subtree: true, attributes: true, attributeFilter: ['src', 'srcset', 'style', 'class'] });
                        setInterval(schedule, 1200);
                        schedule();
                        window.imgsaver_miniClipImageButtonsHooked = true;
                    }
                    // Fix for Google Colab gapi loading issues
                    if (window.location.hostname.includes('colab')) {
                        window.addEventListener('error', (e) => {
                            if (e.message && e.message.includes('gapi')) {
                                console.log('Gapi loading issue detected, attempting to reload...');
                                setTimeout(() => location.reload(), 500);
                            }
                        }, true);
                    }window.addEventListener('mousedown', function() {
    try { if (window.chrome && window.chrome.webview) window.chrome.webview.postMessage({ type: 'focus_pane' }); } catch(e){}
}, true);
window.addEventListener('focus', function() {
    try { if (window.chrome && window.chrome.webview) window.chrome.webview.postMessage({ type: 'focus_pane' }); } catch(e){}
}, true);

                  } catch (imgsaverTopLevelErr) {
                      try {
                          if (window.chrome && window.chrome.webview) {
                              window.chrome.webview.postMessage({
                                  type: 'debug_log',
                                  message: '(' + location.href + (window !== window.top ? ' [IFRAME]' : ' [TOP]') + ') TOP-LEVEL SCRIPT ERROR: ' + (imgsaverTopLevelErr && imgsaverTopLevelErr.stack ? imgsaverTopLevelErr.stack : imgsaverTopLevelErr)
                              });
                          }
                      } catch (reportErr) {}
                  }
                })();";
             return script
                 .Replace("__SHOW_MINI_CLIP_IMAGE_IMPORT_BUTTONS__", showMiniClipImageImportButtons ? "true" : "false")
                 .Replace("__SHOW_QUICK_PASTE_BUTTON__", showQuickPasteButton ? "true" : "false")
                 .Replace("__SHOW_AUTO_PASTE_PINS__", showAutoPastePins ? "true" : "false")
                 .Replace("__AUTO_PASTE_PINS_OPACITY__", autoPastePinsOpacity.ToString(System.Globalization.CultureInfo.InvariantCulture))
                 .Replace("__TARGET_INPUT_PIN_X__", targetInputPinX.ToString(System.Globalization.CultureInfo.InvariantCulture))
                 .Replace("__TARGET_INPUT_PIN_Y__", targetInputPinY.ToString(System.Globalization.CultureInfo.InvariantCulture))
                 .Replace("__TARGET_ACTION_PIN_X__", targetActionPinX.ToString(System.Globalization.CultureInfo.InvariantCulture))
                 .Replace("__TARGET_ACTION_PIN_Y__", targetActionPinY.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        private async void CoreWebView2_NewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
        {
            if (ShouldAllowExternalAuthPopup(e.Uri))
            {
                e.Handled = false;
                return;
            }

            e.Handled = true;
            await AddNewTab(e.Uri);
        }

        private bool ShouldAllowExternalAuthPopup(string? uri)
        {
            if (string.IsNullOrWhiteSpace(uri)) return false;

            try
            {
                var parsedUri = new Uri(uri);
                var host = parsedUri.Host;
                string[] authPopupHosts =
                {
                    "accounts.google.com",
                    "oauth.google.com",
                    "signin.google.com"
                };

                return authPopupHosts.Any(authHost =>
                    host.Equals(authHost, StringComparison.OrdinalIgnoreCase) ||
                    host.EndsWith("." + authHost, StringComparison.OrdinalIgnoreCase));
            }
            catch
            {
                return false;
            }
        }

        private void SyncDownloadProxySettings()
        {
        }

        private async void CoreWebView2_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                var data = JObject.Parse(e.WebMessageAsJson);
                if (data == null) return;

                string? type = data["type"]?.ToString();
                if (type == "getSettings")
                {
                    var resp = new JObject
                    {
                        ["type"] = "initSettings",
                        ["data"] = JObject.FromObject(_currentSettings)
                    };
                    (sender as CoreWebView2)?.PostWebMessageAsJson(resp.ToString());
                    return;
                }

                if (type == "saveSettings")
                {
                    var sData = data["data"];
                    if (sData != null)
                    {
                        if (sData["LoadImages"] != null) _currentSettings.LoadImages = sData["LoadImages"]!.Value<bool>();
                        if (sData["LoadMedia"] != null) _currentSettings.LoadMedia = sData["LoadMedia"]!.Value<bool>();
                        if (sData["EnableJavaScript"] != null) _currentSettings.EnableJavaScript = sData["EnableJavaScript"]!.Value<bool>();
                        if (sData["MuteAudio"] != null) _currentSettings.MuteAudio = sData["MuteAudio"]!.Value<bool>();
                        if (sData["DisableBrowserCache"] != null) _currentSettings.DisableBrowserCache = sData["DisableBrowserCache"]!.Value<bool>();
                        if (sData["CacheMediaOnly"] != null) _currentSettings.CacheMediaOnly = sData["CacheMediaOnly"]!.Value<bool>();
                        if (sData["CacheComfyUiSharedPath"] != null) _currentSettings.CacheComfyUiSharedPath = sData["CacheComfyUiSharedPath"]!.Value<bool>();
                        if (sData["BlockComfyUiTemplates"] != null) _currentSettings.BlockComfyUiTemplates = sData["BlockComfyUiTemplates"]!.Value<bool>();
                        if (sData["RestoreSessionOnStartup"] != null) _currentSettings.RestoreSessionOnStartup = sData["RestoreSessionOnStartup"]!.Value<bool>();
                        if (sData["EnableCombinerBar"] != null) _currentSettings.EnableCombinerBar = sData["EnableCombinerBar"]!.Value<bool>();
                        if (sData["AutoImportImagesToMiniClip"] != null) _currentSettings.AutoImportImagesToMiniClip = sData["AutoImportImagesToMiniClip"]!.Value<bool>();
                        if (sData["ShowMiniClipImageImportButtons"] != null) _currentSettings.ShowMiniClipImageImportButtons = sData["ShowMiniClipImageImportButtons"]!.Value<bool>();
                        if (sData["ShowQuickPasteButton"] != null) _currentSettings.ShowQuickPasteButton = sData["ShowQuickPasteButton"]!.Value<bool>();
                        if (sData["EnableAutoQuickPaste"] != null) _currentSettings.EnableAutoQuickPaste = sData["EnableAutoQuickPaste"]!.Value<bool>();
                        if (sData["ShowAutoPastePins"] != null) _currentSettings.ShowAutoPastePins = sData["ShowAutoPastePins"]!.Value<bool>();
                        if (sData["AutoPinTargetTabNumber"] != null) _currentSettings.AutoPinTargetTabNumber = Math.Clamp(sData["AutoPinTargetTabNumber"]!.Value<int>(), 0, 20);
                        if (sData["ShowFloatingTabSwitcher"] != null) _currentSettings.ShowFloatingTabSwitcher = sData["ShowFloatingTabSwitcher"]!.Value<bool>();
                        if (sData["FloatingTabSwitcherScale"] != null) _currentSettings.FloatingTabSwitcherScale = Math.Clamp(sData["FloatingTabSwitcherScale"]!.Value<int>(), 70, 160);
                        if (sData["QuickSwitchTabA"] != null) _currentSettings.QuickSwitchTabA = Math.Clamp(sData["QuickSwitchTabA"]!.Value<int>(), 1, 20);
                        if (sData["QuickSwitchTabB"] != null) _currentSettings.QuickSwitchTabB = Math.Clamp(sData["QuickSwitchTabB"]!.Value<int>(), 1, 20);
                        if (sData["AutoPastePinsOpacity"] != null) _currentSettings.AutoPastePinsOpacity = sData["AutoPastePinsOpacity"]!.Value<int>();
                        if (sData["ShowFloatingRecordPlayer"] != null) _currentSettings.ShowFloatingRecordPlayer = sData["ShowFloatingRecordPlayer"]!.Value<bool>();
                        if (sData["AutoFocusMiniClip"] != null) _currentSettings.AutoFocusMiniClip = sData["AutoFocusMiniClip"]!.Value<bool>();
                        if (sData["AutoHideStatus"] != null) _currentSettings.AutoHideStatus = sData["AutoHideStatus"]!.Value<bool>();
                        if (sData["BrowserTheme"] != null) _currentSettings.BrowserTheme = sData["BrowserTheme"]!.ToString();
                        if (sData["ProxyMode"] != null) _currentSettings.ProxyMode = sData["ProxyMode"]!.ToString();
                        if (sData["ProxyType"] != null) _currentSettings.ProxyType = sData["ProxyType"]!.ToString();
                        if (sData["ProxyAddress"] != null) _currentSettings.ProxyAddress = sData["ProxyAddress"]!.ToString();
                        if (sData["ProxyPort"] != null) _currentSettings.ProxyPort = sData["ProxyPort"]!.ToString();
                        if (sData["RecordDiagnosticLog"] != null)
                        {
                            bool diag = sData["RecordDiagnosticLog"]!.Value<bool>();
                            _currentSettings.RecordDiagnosticLog = diag;
                            BrowserDiagnosticLogger.SetLogging(diag, this);
                        }

                        _currentSettings.Save(CurrentProfile);
                        RefreshSettings();
                    }
                    return;
                }

                if (type == "setDiagnosticLogging")
                {
                    bool enable = data["enabled"]?.Value<bool>() ?? false;
                    _currentSettings.RecordDiagnosticLog = enable;
                    _currentSettings.Save(CurrentProfile);
                    BrowserDiagnosticLogger.SetLogging(enable, this);
                    UpdateDiagLogIndicator();
                    return;
                }

                if (type == "openDiagnosticLogFile")
                {
                    BrowserDiagnosticLogger.OpenLogFile();
                    return;
                }

                if (type == "clearDiagnosticLogFile")
                {
                    BrowserDiagnosticLogger.ClearLog();
                    return;
                }

                if (type == "imgsaver_diag_event")
                {
                    string cat = data["category"]?.ToString() ?? "CLIENT";
                    string level = data["level"]?.ToString() ?? "INFO";
                    string msg = data["message"]?.ToString() ?? "";
                    string details = data["details"]?.ToString() ?? "";
                    BrowserDiagnosticLogger.Log(cat, level, msg, details);
                    return;
                }

                if (type == "clearBrowserData")
                {
                    bool deleteLogin = data["deleteLogin"]?.Value<bool>() ?? false;
                    CoreWebView2? coreWeb = (sender as CoreWebView2) ?? GetCurrentBrowser()?.CoreWebView2;
                    if (coreWeb != null)
                    {
                        try
                        {
                            if (deleteLogin)
                            {
                                await coreWeb.Profile.ClearBrowsingDataAsync();
                            }
                            else
                            {
                                var dataKinds = CoreWebView2BrowsingDataKinds.DiskCache |
                                                CoreWebView2BrowsingDataKinds.CacheStorage |
                                                CoreWebView2BrowsingDataKinds.ServiceWorkers;
                                await coreWeb.Profile.ClearBrowsingDataAsync(dataKinds);
                            }
                        }
                        catch { }
                    }
                    DeleteDirectoryContents(_permanentCacheFolder);

                    foreach (var tab in _tabNetworkStats.Keys.ToList())
                    {
                        ResetTabNetworkStats(tab);
                    }
                    UpdateStatus(deleteLogin ? "تمام داده‌های ورود و کش مرورگر پاکسازی شدند" : "حافظه کش و فایل‌های موقت با موفقیت پاکسازی شدند", "Cache");
                    return;
                }

                if (type == "analyzeCache")
                {
                    CoreWebView2? coreWeb = (sender as CoreWebView2) ?? GetCurrentBrowser()?.CoreWebView2;
                    var analysis = await BrowserCacheAnalyzer.AnalyzeAsync(_permanentCacheFolder);
                    var resp = new JObject
                    {
                        ["type"] = "cacheAnalysisResult",
                        ["data"] = JObject.FromObject(analysis)
                    };
                    coreWeb?.PostWebMessageAsJson(resp.ToString());
                    return;
                }

                if (type == "deleteCacheCategory")
                {
                    string category = data["category"]?.ToString() ?? "";
                    CoreWebView2? coreWeb = (sender as CoreWebView2) ?? GetCurrentBrowser()?.CoreWebView2;
                    
                    if (category.Equals("all", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            if (coreWeb != null)
                            {
                                var dataKinds = CoreWebView2BrowsingDataKinds.DiskCache |
                                                CoreWebView2BrowsingDataKinds.CacheStorage |
                                                CoreWebView2BrowsingDataKinds.ServiceWorkers;
                                await coreWeb.Profile.ClearBrowsingDataAsync(dataKinds);
                            }
                        }
                        catch { }
                    }

                    var updated = await BrowserCacheAnalyzer.DeleteCategoryAsync(_permanentCacheFolder, category);
                    
                    foreach (var tab in _tabNetworkStats.Keys.ToList())
                    {
                        ResetTabNetworkStats(tab);
                    }

                    string categoryLabel = category switch
                    {
                        "images" => "تصاویر",
                        "media" => "ویدیو و صوت",
                        "webCode" => "کدها و اسکریپت‌ها",
                        "fonts" => "فونت‌ها",
                        "other" => "سایر فایل‌های موقت",
                        "all" => "تمام داده‌ها",
                        _ => category
                    };

                    var resp = new JObject
                    {
                        ["type"] = "cacheAnalysisResult",
                        ["data"] = JObject.FromObject(updated),
                        ["message"] = category.Equals("all", StringComparison.OrdinalIgnoreCase) 
                            ? "تمام فایل‌های کش پاک‌سازی شدند" 
                            : $"فایل‌های {categoryLabel} با موفقیت پاک‌سازی شدند"
                    };
                    coreWeb?.PostWebMessageAsJson(resp.ToString());
                    UpdateStatus($"حافظه کش {categoryLabel} با موفقیت پاک‌سازی شد", "Cache");
                    return;
                }

                if (type == "deleteSiteCache")
                {
                    string domain = data["domain"]?.ToString() ?? "";
                    CoreWebView2? coreWeb = (sender as CoreWebView2) ?? GetCurrentBrowser()?.CoreWebView2;
                    var updated = await BrowserCacheAnalyzer.DeleteSiteAsync(_permanentCacheFolder, domain);

                    var resp = new JObject
                    {
                        ["type"] = "cacheAnalysisResult",
                        ["data"] = JObject.FromObject(updated),
                        ["message"] = $"کش وب‌سایت {domain} با موفقیت حذف شد"
                    };
                    coreWeb?.PostWebMessageAsJson(resp.ToString());
                    UpdateStatus($"کش وب‌سایت {domain} پاک‌سازی شد", "Cache");
                    return;
                }

                if (type == "openCacheFolder")
                {
                    try
                    {
                        if (!System.IO.Directory.Exists(_permanentCacheFolder)) System.IO.Directory.CreateDirectory(_permanentCacheFolder);
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                        {
                            FileName = _permanentCacheFolder,
                            UseShellExecute = true
                        });
                    }
                    catch { }
                    return;
                }

                if (type == "getCombinerData")
                {
                    var cData = _combinerData ?? PromptCombinerStore.Load();
                    var resp = new JObject
                    {
                        ["type"] = "initCombinerData",
                        ["data"] = JObject.FromObject(cData)
                    };
                    (sender as CoreWebView2)?.PostWebMessageAsJson(resp.ToString());
                    return;
                }

                if (type == "saveCombinerData")
                {
                    var cDataToken = data["data"];
                    if (cDataToken != null)
                    {
                        var updatedData = cDataToken.ToObject<PromptCombinerData>();
                        if (updatedData != null)
                        {
                            PromptCombinerStore.Save(updatedData);
                            _combinerData = updatedData;
                            PopulateCombinerFolders();
                            UpdateCombinerRuleBadge();
                            UpdateStatus("تنظیمات کمباینر ذخیره شد", "Combiner");
                        }
                    }
                    return;
                }

                if (type == "applyDiffToCombiner")
                {
                    string customText = data["customText"]?.ToString() ?? "";
                    string customTitle = data["customTitle"]?.ToString() ?? "";

                    _combinerData = _combinerData ?? PromptCombinerStore.Load();
                    if (_combinerData != null)
                    {
                        var activeFolder = _combinerData.Folders?.FirstOrDefault(f => f.Id == _combinerData.ActiveFolderId);
                        if (activeFolder == null || !activeFolder.IsCustomInput)
                        {
                            // If active folder is not custom input, find the first custom input folder
                            activeFolder = _combinerData.Folders?.FirstOrDefault(f => f.IsCustomInput);
                            if (activeFolder != null)
                            {
                                _combinerData.ActiveFolderId = activeFolder.Id;
                            }
                        }

                        if (activeFolder != null && activeFolder.IsCustomInput)
                        {
                            activeFolder.CustomInputText = customText;
                            if (!string.IsNullOrWhiteSpace(customTitle))
                            {
                                activeFolder.CustomTitle = customTitle;
                            }
                            activeFolder.IsCustomInputActive = !string.IsNullOrWhiteSpace(customText);

                            PromptCombinerStore.Save(_combinerData);

                            // Update bottom bar UI controls
                            _isUpdatingCustomInputText = true;
                            if (TxtCombinerCustomInput != null)
                            {
                                TxtCombinerCustomInput.Text = customText;
                            }
                            if (TxtCombinerCustomTitle != null && !string.IsNullOrWhiteSpace(customTitle))
                            {
                                TxtCombinerCustomTitle.Text = customTitle;
                            }
                            _isUpdatingCustomInputText = false;

                            PopulateCombinerFolders();
                            RenderCombinerButtons();
                            UpdateCombinerActiveCountBadge();
                            UpdateStatus("✨ تفاوت پرامپت با موفقیت به متن سفارشی اعمال شد", "Combiner");
                        }
                    }
                    return;
                }

                if (type == "pageFullyLoaded")
                {
                    var tabItem = GetTabItemForCoreWebView2(sender as CoreWebView2) ?? (BrowserTabs.SelectedItem as TabItem);
                    if (tabItem != null)
                    {
                        SetTabLoadingState(tabItem, false);
                        UpdateTabStatusOverlay(tabItem, "۱۰۰٪ بارگیری کامل شد (تمام اسکریپت‌ها و داده‌ها آماده‌اند)");
                        UpdateStatus(data["url"]?.ToString() ?? "", "۱۰۰٪ لود کامل (آماده)");
                    }
                    return;
                }

                if (type == "keyup")
                {
                    HandleKeyUp(data["key"]?.ToString());
                    return;
                }

                if (type == "miniClipImageImport")
                {
                    string? uri = data["uri"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(uri))
                        await ManualImportImageToMiniClipAsync(sender as CoreWebView2, uri);
                }

                if (type == "debug_log")
                {
                    DebugLog("[JS] " + (data["message"]?.ToString() ?? ""));
                }

                if (type == "update_target_pin")
                {
                    string? pin = data["pin"]?.ToString();
                    double x = data["x"]?.ToObject<double>() ?? 0;
                    double y = data["y"]?.ToObject<double>() ?? 0;
                    if (x >= 0 && y >= 0)
                    {
                        if (pin == "input")
                        {
                            _currentSettings.TargetInputPinX = x;
                            _currentSettings.TargetInputPinY = y;
                        }
                        else if (pin == "action")
                        {
                            _currentSettings.TargetActionPinX = x;
                            _currentSettings.TargetActionPinY = y;
                        }
                        _currentSettings.Save(CurrentProfile);
                    }
                    return;
                }

                if (type == "quick_paste_click")
                {
                    long nowTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    if (nowTime - _lastQuickPasteTime < 800)
                    {
                        return; // Ignore rapid duplicate messages
                    }
                    _lastQuickPasteTime = nowTime;

                    // STRATEGY: perform the ENTIRE interaction at the highest possible
                    // layer -- real OS-level mouse click + real OS-level Ctrl+V, both
                    // delivered through SendInput into the actual Windows input queue.
                    // No DOM API (.focus(), dispatchEvent, execCommand) is used at all,
                    // so there is nothing for a strict site (e.g. seaart.ai's LiteGraph
                    // canvas inside its iframe) to detect or block -- from the browser
                    // engine's perspective this is 100% identical to the user physically
                    // clicking the field and pressing Ctrl+V themselves.
                    DebugLog("[C#] quick_paste_click received");
                    try
                    {
                        double cssX = data["x"]?.ToObject<double>() ?? 0;
                        double cssY = data["y"]?.ToObject<double>() ?? 0;
                        var browser = GetCurrentBrowser();
                        DebugLog($"[C#] GetCurrentBrowser() == null ? {browser == null}, css=({cssX},{cssY})");

                        System.Windows.Point screenPoint = default;
                        bool gotPoint = false;

                        Dispatcher.Invoke(() =>
                        {
                            if (browser == null) return;

                            // Make sure our window is the real OS foreground window first,
                            // otherwise the click could land on top of another application.
                            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                            bool fgOk = hwnd != IntPtr.Zero && SetForegroundWindow(hwnd);
                            this.Activate();

                            // WebView2 CSS pixels must be scaled by the current ZoomFactor
                            // so that physical mouse coordinates land exactly on the element
                            // even when the page is zoomed in or zoomed out (Ctrl + mouse wheel).
                            double zoom = browser.ZoomFactor;
                            if (zoom <= 0.01) zoom = 1.0;

                            double localX = cssX * zoom;
                            double localY = cssY * zoom;

                            screenPoint = browser.PointToScreen(new System.Windows.Point(localX, localY));
                            gotPoint = true;
                            DebugLog($"[C#] hwnd={hwnd} SetForegroundWindow ok={fgOk} zoom={zoom} css=({cssX},{cssY}) local=({localX},{localY}) screenPoint={screenPoint}");
                        });

                        if (!gotPoint)
                        {
                            DebugLog("[C#] aborting: could not resolve screen point (browser null?)");
                            return;
                        }

                        // 1) Wait a moment to ensure touch/tablet release transitions are fully completed
                        // by the OS before we simulate a mouse click (prevents contextmenu/selection issues).
                        await System.Threading.Tasks.Task.Delay(150);

                        // 2) Real, physical mouse click at the exact pixel of the field.
                        // This is what actually (re)creates focus on the field from the
                        // browser engine's point of view -- no .focus() call involved.
                        Dispatcher.Invoke(() => SendRealMouseClick((int)screenPoint.X, (int)screenPoint.Y));
                        DebugLog($"[C#] Physical click sent at ({screenPoint.X},{screenPoint.Y})");

                        // 3) Give the site's own click/focus handling a moment to run
                        // before we paste, same as a real human would naturally do.
                        await System.Threading.Tasks.Task.Delay(120);

                        // 3) Real, physical Ctrl+A followed by Ctrl+V to select all and replace.
                        Dispatcher.Invoke(() =>
                        {
                            InputSimulator.SimulateSelectAll();
                        });
                        await System.Threading.Tasks.Task.Delay(50);
                        Dispatcher.Invoke(() =>
                        {
                            SendNativeCtrlV();
                            DebugLog("[C#] Ctrl+A and Ctrl+V dispatched to replace input text.");
                        });
                    }
                    catch (Exception ex)
                    {
                        DebugLog("[C#] EXCEPTION in quick_paste_click: " + ex);
                    }
                }
            }
            catch { }
        }

        private static readonly string _debugLogPath = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "imgsaver_paste_debug.log");

        /// <summary>
        /// Temporary diagnostic logging for the BR Paste feature. Writes timestamped
        /// lines to a log file on the Desktop so we can see exactly which step fails
        /// on tricky sites (like seaart.ai's iframe-hosted, canvas-based node editor)
        /// without needing a debugger attached. Safe to remove once the feature is
        /// confirmed working everywhere.
        /// </summary>
        private void DebugLog(string message)
        {
            // Logging disabled
        }

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, BRINPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        private const int BR_INPUT_MOUSE = 0;
        private const uint BR_MOUSEEVENTF_MOVE = 0x0001;
        private const uint BR_MOUSEEVENTF_LEFTDOWN = 0x0002;
        private const uint BR_MOUSEEVENTF_LEFTUP = 0x0004;
        private const uint BR_MOUSEEVENTF_ABSOLUTE = 0x8000;
        private const uint BR_MOUSEEVENTF_VIRTUALDESK = 0x4000;
        private const int BR_SM_XVIRTUALSCREEN = 76;
        private const int BR_SM_YVIRTUALSCREEN = 77;
        private const int BR_SM_CXVIRTUALSCREEN = 78;
        private const int BR_SM_CYVIRTUALSCREEN = 79;

        [StructLayout(LayoutKind.Sequential)]
        private struct BRMOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct BRINPUTUNION
        {
            [FieldOffset(0)] public BRMOUSEINPUT mi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BRINPUT
        {
            public uint type;
            public BRINPUTUNION U;
        }

        /// <summary>
        /// Sends a genuine OS-level left mouse click at the given absolute screen
        /// coordinates via SendInput. This goes through the real Windows input queue,
        /// the exact same path a physical mouse click takes, so the browser engine
        /// (and any JS running on the page, including inside iframes) cannot tell it
        /// apart from the user actually clicking there. Unlike a JS-dispatched
        /// MouseEvent or a WPF-level .focus() call, there is no synthetic-event flag
        /// or software focus API involved for a strict site to detect or block.
        /// </summary>
        private static void SendRealMouseClick(int x, int y)
        {
            int screenLeft = GetSystemMetrics(BR_SM_XVIRTUALSCREEN);
            int screenTop = GetSystemMetrics(BR_SM_YVIRTUALSCREEN);
            int screenWidth = Math.Max(1, GetSystemMetrics(BR_SM_CXVIRTUALSCREEN));
            int screenHeight = Math.Max(1, GetSystemMetrics(BR_SM_CYVIRTUALSCREEN));

            int absX = ((x - screenLeft) * 65536) / screenWidth;
            int absY = ((y - screenTop) * 65536) / screenHeight;

            uint moveFlags = BR_MOUSEEVENTF_MOVE | BR_MOUSEEVENTF_ABSOLUTE | BR_MOUSEEVENTF_VIRTUALDESK;
            uint downFlags = BR_MOUSEEVENTF_LEFTDOWN | BR_MOUSEEVENTF_ABSOLUTE | BR_MOUSEEVENTF_VIRTUALDESK;
            uint upFlags = BR_MOUSEEVENTF_LEFTUP | BR_MOUSEEVENTF_ABSOLUTE | BR_MOUSEEVENTF_VIRTUALDESK;

            BRINPUT MakeMouse(uint flags) => new BRINPUT
            {
                type = BR_INPUT_MOUSE,
                U = new BRINPUTUNION { mi = new BRMOUSEINPUT { dx = absX, dy = absY, dwFlags = flags } }
            };

            var move = MakeMouse(moveFlags);
            SendInput(1, new BRINPUT[] { move }, Marshal.SizeOf(typeof(BRINPUT)));

            var down = MakeMouse(downFlags);
            var up = MakeMouse(upFlags);
            SendInput(1, new BRINPUT[] { down }, Marshal.SizeOf(typeof(BRINPUT)));
            SendInput(1, new BRINPUT[] { up }, Marshal.SizeOf(typeof(BRINPUT)));
        }

        /// <summary>
        /// Simulates a real, OS-level Ctrl+V keystroke via the project's existing
        /// InputSimulator helper (SendInput-based). This is delivered through the
        /// normal Windows input queue, so it's indistinguishable from the user
        /// actually pressing Ctrl+V — which is what makes it work with editors
        /// (e.g. seaart.ai's workflow canvas) that ignore synthetic JS/DOM events and
        /// only react to trusted native input.
        /// </summary>
        private void SendNativeCtrlV()
        {
            InputSimulator.SimulatePaste();
        }

        private void HandleKeyUp(string? key)
        {
            if (string.IsNullOrEmpty(key)) return;
            var browser = GetCurrentBrowser();
            if (browser == null) return;
            if (key == " ")
            {
                var match = SnippetManager.FindMatch(_typeBuffer);
                if (match != null)
                {
                    string jsonVal = System.Text.Json.JsonSerializer.Serialize(match.Value);
                    string script = $"if(window.imgsaver_insertSnippet) window.imgsaver_insertSnippet({jsonVal}, {match.Key.Length + 1});";
                    _ = browser.CoreWebView2.ExecuteScriptLoggedAsync("SnippetExpansion", script);
                    _typeBuffer = "";
                    SpawnParticles();
                }
                else { _typeBuffer = ""; }
                return;
            }
            if (key == "Enter" || key == "Tab" || key == "Escape") { _typeBuffer = ""; return; }
            if (key == "Backspace") { if (_typeBuffer.Length > 0) _typeBuffer = _typeBuffer.Substring(0, _typeBuffer.Length - 1); return; }
            if (key.Length == 1)
            {
                _typeBuffer += char.ToLower(key[0]);
                if (_typeBuffer.Length > 30) _typeBuffer = _typeBuffer.Substring(_typeBuffer.Length - 30);
                var match = SnippetManager.FindMatch(_typeBuffer);
                if (match != null && !SnippetManager.IsPotentialMatch(_typeBuffer) && !SnippetManager.IsPotentialMatch(match.Key))
                {
                    string jsonVal = System.Text.Json.JsonSerializer.Serialize(match.Value);
                    string script = $"if(window.imgsaver_insertSnippet) window.imgsaver_insertSnippet({jsonVal}, {match.Key.Length});";
                    _ = browser.CoreWebView2.ExecuteScriptLoggedAsync("SnippetExpansion", script);
                    _typeBuffer = "";
                    SpawnParticles();
                }
            }
        }

        private void SpawnParticles()
        {
            try
            {
                Random rnd = new Random();
                string[] particles = { "*", "+", "x", "." };
                int count = rnd.Next(5, 10);
                double startX = this.ActualWidth / 2;
                double startY = this.ActualHeight / 2;
                for (int i = 0; i < count; i++)
                {
                    TextBlock p = new TextBlock { Text = particles[rnd.Next(particles.Length)], FontSize = rnd.Next(14, 24), RenderTransformOrigin = new System.Windows.Point(0.5, 0.5), IsHitTestVisible = false, FontFamily = new System.Windows.Media.FontFamily("Segoe UI Emoji") };
                    Canvas.SetLeft(p, startX); Canvas.SetTop(p, startY);
                    TransformGroup group = new TransformGroup();
                    TranslateTransform trans = new TranslateTransform();
                    RotateTransform rot = new RotateTransform();
                    ScaleTransform scale = new ScaleTransform { ScaleX = 0, ScaleY = 0 };
                    group.Children.Add(scale); group.Children.Add(rot); group.Children.Add(trans);
                    p.RenderTransform = group; ParticleCanvas.Children.Add(p);
                    AnimateParticle(p, trans, rot, scale, rnd);
                }
            }
            catch { }
        }

        private void AnimateParticle(TextBlock particle, TranslateTransform trans, RotateTransform rot, ScaleTransform scale, Random rnd)
        {
            double durationSec = rnd.NextDouble() * 0.5 + 0.3;
            Duration duration = new Duration(TimeSpan.FromSeconds(durationSec));
            double angle = rnd.NextDouble() * 2 * Math.PI;
            double speed = rnd.Next(100, 300);
            DoubleAnimation animX = new DoubleAnimation(0, Math.Cos(angle) * speed, duration);
            DoubleAnimation animY = new DoubleAnimation(0, Math.Sin(angle) * speed, duration);
            animX.EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut };
            animY.EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut };
            trans.BeginAnimation(TranslateTransform.XProperty, animX);
            trans.BeginAnimation(TranslateTransform.YProperty, animY);
            rot.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, rnd.Next(-360, 360), duration));
            DoubleAnimation animScale = new DoubleAnimation(0, 1.5, new Duration(TimeSpan.FromSeconds(0.15)));
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, animScale);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, animScale);
            DoubleAnimation animFade = new DoubleAnimation(1, 0, duration);
            particle.BeginAnimation(UIElement.OpacityProperty, animFade);
        }

        /// <summary>
        /// Automatically performs the 2-step Quick Paste & Action sequence completely in the background:
        /// 1) Injects & replaces new prompt into the specified input coordinates (Pin 1)
        /// 2) Simulates web touch/click at the target action coordinates (Pin 2)
        /// NOTE: Does NOT steal OS focus, activate windows, or move/click physical mouse, so user can keep working in Chrome etc.
        /// </summary>
        public async Task ExecuteAutoQuickPasteAndActionAsync(string textToPaste)
        {
            if (_currentSettings == null || !_currentSettings.EnableAutoQuickPaste || _isAutoQuickPastePaused)
            {
                if (AppLogManager.IsRecording)
                {
                    AppLogManager.Log("Browser", "پیست خودکار انجام نشد", "ویژگی AutoQuickPaste غیرفعال یا متوقف است.", "WARN");
                }
                return;
            }

            try
            {
                var browser = GetAutoPinTargetBrowser();
                if (browser == null || browser.CoreWebView2 == null)
                {
                    AppLogManager.Log("Browser", "عدم دسترسی به مرورگر فعال", "کنترل CoreWebView2 یا تب جاری مرورگر آماده نیست.", "WARN");
                    return;
                }

                double pin1X = _currentSettings.TargetInputPinX;
                double pin1Y = _currentSettings.TargetInputPinY;
                double pin2X = _currentSettings.TargetActionPinX;
                double pin2Y = _currentSettings.TargetActionPinY;

                AppLogManager.Log("Browser", "شروع پیست خودکار در صفحه وب", 
                    $"تزریق متن در پین ۱ ({pin1X:F0}, {pin1Y:F0}) و سپس کلیک روی پین ۲ ({pin2X:F0}, {pin2Y:F0})", "INFO", textToPaste);

                // Step 1: Pure in-browser text replacement at Pin 1 without touching OS foreground or mouse
                string encodedText = System.Text.Json.JsonSerializer.Serialize(textToPaste);
                string pasteScript = $@"
                (function() {{
                    try {{
                        const PIN_RADIUS = 19;
                        const x = {pin1X.ToString(System.Globalization.CultureInfo.InvariantCulture)} + PIN_RADIUS;
                        const y = {pin1Y.ToString(System.Globalization.CultureInfo.InvariantCulture)} + PIN_RADIUS;
                        
                        function findDeepInput(rootX, rootY) {{
                            const pin1 = document.getElementById('imgsaver_pin_input');
                            const pin2 = document.getElementById('imgsaver_pin_action');
                            if (pin1) pin1.style.setProperty('pointer-events', 'none', 'important');
                            if (pin2) pin2.style.setProperty('pointer-events', 'none', 'important');
                            try {{
                                let el = null;
                                if (document.elementsFromPoint) {{
                                    const list = document.elementsFromPoint(rootX, rootY);
                                    for (let c of list) {{
                                        if (c && c.id !== 'imgsaver_pin_input' && c.id !== 'imgsaver_pin_action') {{
                                            el = c;
                                            break;
                                        }}
                                    }}
                                }}
                                if (!el) el = document.elementFromPoint(rootX, rootY);
                                if (!el) return null;

                                if (el.tagName === 'IFRAME') {{
                                    try {{
                                        const rect = el.getBoundingClientRect();
                                        const innerDoc = el.contentDocument || (el.contentWindow && el.contentWindow.document);
                                        if (innerDoc && innerDoc.elementFromPoint) {{
                                            const innerTarget = innerDoc.elementFromPoint(rootX - rect.left, rootY - rect.top);
                                            if (innerTarget) return innerTarget;
                                        }}
                                    }} catch (err) {{}}
                                }}
                                if (el.shadowRoot && el.shadowRoot.elementFromPoint) {{
                                    const inner = el.shadowRoot.elementFromPoint(rootX, rootY);
                                    if (inner) return inner;
                                }}
                                return el;
                            }} finally {{
                                if (pin1) pin1.style.setProperty('pointer-events', 'auto', 'important');
                                if (pin2) pin2.style.setProperty('pointer-events', 'auto', 'important');
                            }}
                        }}

                        let target = findDeepInput(x, y);
                        if (target) {{
                            const inputLike = target.closest('input:not([type=""hidden""]):not([type=""checkbox""]):not([type=""radio""]), textarea, [contenteditable=""true""], [role=""textbox""]');
                            if (inputLike) target = inputLike;

                            if (typeof target.focus === 'function') target.focus();

                            if (target.tagName === 'INPUT' || target.tagName === 'TEXTAREA') {{
                                const proto = target.tagName === 'TEXTAREA' ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
                                const desc = Object.getOwnPropertyDescriptor(proto, 'value');
                                if (desc && desc.set) {{
                                    desc.set.call(target, {encodedText});
                                }} else {{
                                    target.value = {encodedText};
                                }}
                                target.setSelectionRange({encodedText}.length, {encodedText}.length);
                                ['input', 'change'].forEach(ev => target.dispatchEvent(new Event(ev, {{ bubbles: true }})));
                            }} else if (target.isContentEditable || target.getAttribute('contenteditable') === 'true') {{
                                target.innerText = {encodedText};
                                target.dispatchEvent(new Event('input', {{ bubbles: true }}));
                            }} else {{
                                // Generic fallback for custom wrappers (e.g. Monaco/CodeMirror)
                                const childInput = target.querySelector('textarea, input, [contenteditable=""true""]');
                                if (childInput) {{
                                    if (typeof childInput.focus === 'function') childInput.focus();
                                    if (childInput.tagName === 'INPUT' || childInput.tagName === 'TEXTAREA') {{
                                        childInput.value = {encodedText};
                                        ['input', 'change'].forEach(ev => childInput.dispatchEvent(new Event(ev, {{ bubbles: true }})));
                                    }} else {{
                                        childInput.innerText = {encodedText};
                                        childInput.dispatchEvent(new Event('input', {{ bubbles: true }}));
                                    }}
                                }}
                            }}
                        }}
                    }} catch (e) {{}}
                }})();";
                await browser.CoreWebView2.ExecuteScriptAsync(pasteScript);

                // Step 2: Touch/Click target action button (Pin 2) inside browser without taking over OS mouse/window
                // Comfortable delay so the user can see text pasted, and reactive frameworks (React/Vue) have time to enable the button
                int delay = Math.Max(450, _currentSettings.AutoActionDelayMs);
                await Task.Delay(delay);

                await ExecuteAutoPinActionAsync();
            }
            catch { }
        }

        /// <summary>
        /// Simulates web touch/click at the target action coordinates (Pin 2 / Auto Pin 2) inside the browser.
        /// Executes the exact same click action as defined for Auto Pin 2 without stealing OS focus or moving mouse.
        /// </summary>
        public async Task ExecuteAutoPinActionAsync()
        {
            if (_currentSettings == null) return;

            try
            {
                var browser = GetAutoPinTargetBrowser();
                if (browser == null || browser.CoreWebView2 == null)
                {
                    AppLogManager.Log("Browser", "کلیک خودکار ناموفق", "CoreWebView2 مرورگر آماده نیست.", "WARN");
                    return;
                }

                double pin2X = _currentSettings.TargetActionPinX;
                double pin2Y = _currentSettings.TargetActionPinY;

                AppLogManager.Log("Browser", "شبیه‌سازی کلیک در پین ۲ (دکمه اکشن)", $"مختصات: X={pin2X:F0}, Y={pin2Y:F0}", "INFO");

                string clickScript = $@"
                (async function() {{
                    try {{
                        const PIN_RADIUS = 19;
                        const x = {pin2X.ToString(System.Globalization.CultureInfo.InvariantCulture)} + PIN_RADIUS;
                        const y = {pin2Y.ToString(System.Globalization.CultureInfo.InvariantCulture)} + PIN_RADIUS;
                        
                        function findDeepTarget(rootX, rootY) {{
                            const pin1 = document.getElementById('imgsaver_pin_input');
                            const pin2 = document.getElementById('imgsaver_pin_action');
                            if (pin1) pin1.style.setProperty('pointer-events', 'none', 'important');
                            if (pin2) pin2.style.setProperty('pointer-events', 'none', 'important');
                            try {{
                                let el = null;
                                if (document.elementsFromPoint) {{
                                    const list = document.elementsFromPoint(rootX, rootY);
                                    for (let c of list) {{
                                        if (c && c.id !== 'imgsaver_pin_input' && c.id !== 'imgsaver_pin_action') {{
                                            el = c;
                                            break;
                                        }}
                                    }}
                                }}
                                if (!el) el = document.elementFromPoint(rootX, rootY);
                                if (!el) return null;

                                if (el.tagName === 'IFRAME') {{
                                    try {{
                                        const rect = el.getBoundingClientRect();
                                        const innerDoc = el.contentDocument || (el.contentWindow && el.contentWindow.document);
                                        if (innerDoc && innerDoc.elementFromPoint) {{
                                            const innerTarget = innerDoc.elementFromPoint(rootX - rect.left, rootY - rect.top);
                                            if (innerTarget) return innerTarget;
                                        }}
                                    }} catch (err) {{}}
                                }}
                                if (el.shadowRoot && el.shadowRoot.elementFromPoint) {{
                                    const inner = el.shadowRoot.elementFromPoint(rootX, rootY);
                                    if (inner) return inner;
                                }}
                                return el;
                            }} finally {{
                                if (pin1) pin1.style.setProperty('pointer-events', 'auto', 'important');
                                if (pin2) pin2.style.setProperty('pointer-events', 'auto', 'important');
                            }}
                        }}

                        let target = findDeepTarget(x, y);
                        if (!target) return;

                        const btnLike = target.closest('button, [role=""button""], a, input[type=""submit""], input[type=""button""], [tabindex], [onclick], [class*=""btn""], [class*=""button""]');
                        const clickTarget = btnLike || target;

                        // If the button is temporarily disabled after input update, wait a brief moment for it to enable
                        if (clickTarget.disabled || clickTarget.getAttribute('aria-disabled') === 'true') {{
                            for (let i = 0; i < 6; i++) {{
                                await new Promise(r => setTimeout(r, 50));
                                if (!clickTarget.disabled && clickTarget.getAttribute('aria-disabled') !== 'true') break;
                            }}
                        }}

                        if (typeof clickTarget.focus === 'function') {{
                            try {{ clickTarget.focus(); }} catch(e){{}}
                        }}

                        const rect = clickTarget.getBoundingClientRect ? clickTarget.getBoundingClientRect() : {{ left: x, top: y, width: 0, height: 0 }};
                        const clickX = (rect.width > 0 && rect.height > 0) ? (rect.left + rect.width / 2) : x;
                        const clickY = (rect.height > 0 && rect.height > 0) ? (rect.top + rect.height / 2) : y;

                        const opts = {{
                            bubbles: true,
                            cancelable: true,
                            composed: true,
                            view: window,
                            clientX: clickX,
                            clientY: clickY,
                            screenX: clickX,
                            screenY: clickY,
                            pointerId: 1,
                            pointerType: 'mouse',
                            width: 1,
                            height: 1,
                            pressure: 0.5,
                            isPrimary: true,
                            button: 0,
                            buttons: 1
                        }};

                        try {{ clickTarget.dispatchEvent(new PointerEvent('pointerdown', opts)); }} catch (e) {{}}
                        try {{ clickTarget.dispatchEvent(new MouseEvent('mousedown', opts)); }} catch (e) {{}}
                        opts.buttons = 0;
                        try {{ clickTarget.dispatchEvent(new PointerEvent('pointerup', opts)); }} catch (e) {{}}
                        try {{ clickTarget.dispatchEvent(new MouseEvent('mouseup', opts)); }} catch (e) {{}}
                        if (typeof clickTarget.click === 'function') {{
                            clickTarget.click();
                        }} else if (typeof target.click === 'function') {{
                            target.click();
                        }} else {{
                            try {{ clickTarget.dispatchEvent(new MouseEvent('click', opts)); }} catch (e) {{}}
                        }}
                    }} catch (e) {{}}
                }})();";
                await browser.CoreWebView2.ExecuteScriptAsync(clickScript);
            }
            catch { }
        }
    }
}
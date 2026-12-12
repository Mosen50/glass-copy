const { contextBridge, ipcRenderer } = require('electron');

function subscribe(channel, callback) {
  const listener = (_event, payload) => callback(payload);
  ipcRenderer.on(channel, listener);
  return () => { ipcRenderer.removeListener(channel, listener); };
}

contextBridge.exposeInMainWorld('glassCopy', {
  onCopyEvent: callback => subscribe('glass-copy:copy-event', callback),
  onDismiss: callback => subscribe('glass-copy:dismiss', callback),
  onSettingsChange: callback => subscribe('glass-copy:settings-change', callback),
  getSettings: () => ipcRenderer.invoke('glass-copy:get-settings'),
  updateSettings: partial => ipcRenderer.invoke('glass-copy:update-settings', partial),
  triggerDemo: payload => ipcRenderer.invoke('glass-copy:trigger-demo', payload),
  windowControls: {
    minimize: () => { ipcRenderer.send('glass-copy:minimize'); },
    close: () => { ipcRenderer.send('glass-copy:close'); },
  },
});

// Lluna for VS Code: starts 'lluna lsp' and connects it to the editor (plan §6.5).
'use strict';

const path = require('path');
const vscode = require('vscode');
const { LanguageClient } = require('vscode-languageclient/node');

let client;

function folderPath() {
  const folders = vscode.workspace.workspaceFolders;
  return folders && folders.length > 0 ? folders[0].uri.fsPath : undefined;
}

function resolve(p) {
  const root = folderPath();
  return root && !path.isAbsolute(p) ? path.join(root, p) : p;
}

function activate(context) {
  const config = vscode.workspace.getConfiguration('lluna');
  const command = config.get('server.command', 'lluna');
  const args = config.get('server.args', []).concat(['lsp']);
  // No 'transport': the server talks over stdio already, and a transport would add '--stdio'.
  const serverOptions = { command, args };
  const clientOptions = {
    documentSelector: [{ scheme: 'file', language: 'lluna' }],
    initializationOptions: {
      declarations: config.get('declarations', []).map(resolve),
      paths: config.get('paths', []).map(resolve),
      lints: config.get('lints', false),
    },
  };
  client = new LanguageClient('lluna', 'Lluna', serverOptions, clientOptions);
  context.subscriptions.push(vscode.workspace.onDidChangeConfiguration((e) => {
    if (e.affectsConfiguration('lluna')) {
      vscode.window.showInformationMessage('Lluna: reload the window to apply the new settings.');
    }
  }));
  return client.start();
}

function deactivate() {
  return client ? client.stop() : undefined;
}

module.exports = { activate, deactivate };

import type { SidebarsConfig } from '@docusaurus/plugin-content-docs';

// One list, in reading order. A page is named by its path under docs/, without the extension.
const sidebars: SidebarsConfig = {
  docs: [
    {
      type: 'category',
      label: 'Bullseye',
      collapsible: false,
      items: ['index', 'hardware', 'installation', 'install-methods', 'proxmox', 'updating'],
    },
    {
      type: 'category',
      label: 'Using Bullseye',
      collapsible: false,
      items: ['users', 'sound', 'notifications', 'modes', 'health', 'cases', 'network', 'logs', 'camera-time', 'camera-events', 'detection', 'zones', 'ptz', 'autotrack', 'modules', 'background-analysis', 'models', 'plates', 'faces', 'face-coverage', 'smart-search'],
    },
    {
      type: 'category',
      label: 'Configuration',
      collapsible: false,
      items: ['configuration/index', 'configuration/planned-settings'],
    },
    {
      type: 'category',
      label: 'Cameras',
      collapsible: false,
      items: ['cameras/index', 'cameras/discovery', 'cameras/camera-notes'],
    },
    {
      type: 'category',
      label: 'Recording and storage',
      collapsible: false,
      items: ['recording/index', 'recording/gapcheck'],
    },
    {
      type: 'category',
      label: 'Troubleshooting',
      collapsible: false,
      items: ['troubleshooting/logging', 'troubleshooting/common-problems', 'troubleshooting/analysis-replay'],
    },
    {
      type: 'category',
      label: 'Development',
      collapsible: false,
      items: ['development/index', 'development/camera-simulator', 'development/web-app', 'development/measuring-faces'],
    },
    {
      type: 'category',
      label: 'Roadmap',
      collapsible: false,
      items: ['roadmap'],
    },
  ],
};

export default sidebars;

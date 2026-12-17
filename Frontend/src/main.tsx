import '@douyinfe/semi-ui/lib/es/react19-adapter';
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { ConfigProvider } from './semi';
import zhCN from '@douyinfe/semi-ui/lib/es/locale/source/zh_CN';
import App from './App';
import './styles.css';

createRoot(document.getElementById('root')!).render(
    <StrictMode>
        <ConfigProvider locale={zhCN}>
            <App />
        </ConfigProvider>
    </StrictMode>,
);

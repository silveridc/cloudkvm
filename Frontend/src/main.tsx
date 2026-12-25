import '@douyinfe/semi-ui/lib/es/react19-adapter';
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { ConfigProvider } from './semi';
import semiZhCN from '@douyinfe/semi-ui/lib/es/locale/source/zh_CN';
import semiEnUS from '@douyinfe/semi-ui/lib/es/locale/source/en_US';
import { I18nProvider, useI18n } from './i18n';
import App from './App';
import './styles.css';

function LocalizedApp() {
    const { locale } = useI18n();
    return <ConfigProvider locale={locale === 'en-US' ? semiEnUS : semiZhCN}><App /></ConfigProvider>;
}

createRoot(document.getElementById('root')!).render(
    <StrictMode>
        <I18nProvider>
            <LocalizedApp />
        </I18nProvider>
    </StrictMode>,
);

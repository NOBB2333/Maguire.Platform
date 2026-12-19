import { createApp } from 'vue'
import VxeUIBase from 'vxe-pc-ui'
import 'vxe-pc-ui/lib/style.css'
import VxeUITable from 'vxe-table'
import 'vxe-table/lib/style.css'
import './style.css'
import App from './App.vue'
import { router } from './router'

const app = createApp(App)
app.use(router)
app.use(VxeUIBase)
app.use(VxeUITable)
app.mount('#app')

import { useApp, ScreenFrame } from '../app'
import { Loader, ShelfRow, useAsync } from '../components'

export function Home(props: { active: boolean }) {
  const { api } = useApp()
  const home = useAsync(() => api.home(), [api])
  return (
    <ScreenFrame active={props.active}>
      <h1 class="page-title">Home</h1>
      <Loader state={home}>
        {(h) => h.shelves.length
          ? <>{h.shelves.map((s, i) => <ShelfRow key={s.title + i} title={s.title} items={s.items} first={i === 0} />)}</>
          : <p class="hint">Nothing on the home page right now. Try Search.</p>}
      </Loader>
    </ScreenFrame>
  )
}

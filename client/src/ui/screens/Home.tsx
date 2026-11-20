import { useApp, ScreenFrame } from '../app'
import { Button, EmptyState, Icon, Loader, ShelfRow, ShelfSkeleton, useAsync } from '../components'

export function Home(props: { active: boolean }) {
  const { api, nav } = useApp()
  const home = useAsync(() => api.home(), [api])
  return (
    <ScreenFrame active={props.active}>
      <h1 class="page-title">Home</h1>
      <Loader state={home} skeleton={<ShelfSkeleton rows={3} />}>
        {(h) => h.shelves.length
          ? <>{h.shelves.map((s, i) => <ShelfRow key={s.title + i} title={s.title} items={s.items} first={i === 0} />)}</>
          : (
            <EmptyState icon="music" title="Nothing on Home right now" text="YouTube Music sent an empty page. Search for something to play.">
              <Button first onClick={() => nav.tab({ name: 'search' })}><Icon name="search" />Search</Button>
            </EmptyState>
          )}
      </Loader>
    </ScreenFrame>
  )
}

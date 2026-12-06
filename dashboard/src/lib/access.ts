import { createContext, useContext } from 'react'

export const CanEditContext = createContext(true)

export const useCanEdit = () => useContext(CanEditContext)
